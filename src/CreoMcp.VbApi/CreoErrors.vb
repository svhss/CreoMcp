Imports System.Runtime.InteropServices
Imports System.Text.RegularExpressions
Imports CreoMcp.Core.Errors

''' <summary>
''' Translates VB API exceptions into CreoException.
''' VB API failures surface as COMException whose Message holds the pfc exception class name,
''' e.g. "pfcExceptions::XToolkitNotFound" (seen live in Creo 12.4), or "pfcXToolkitNotFound" /
''' "IpfcXToolkitNotFound" as the docs write it.
''' </summary>
Public Module CreoErrors

    Private ReadOnly PfcName As New Regex("I?pfc(?:Exceptions::)?(X[A-Za-z]+)", RegexOptions.Compiled)

    ''' <summary>The pfc exception name without prefix (e.g. "XToolkitNotFound"), or Nothing if not a VB API error.</summary>
    Public Function PfcErrorName(ex As Exception) As String
        If ex Is Nothing Then Return Nothing
        Dim m = PfcName.Match(If(ex.Message, ""))
        If m.Success Then Return m.Groups(1).Value
        Return Nothing
    End Function

    Public Function IsPfcError(ex As Exception, name As String) As Boolean
        ' Ignore case: the docs spell XProeWasNotConnected / XProEWasNotConnected both ways.
        Return String.Equals(PfcErrorName(ex), name, StringComparison.OrdinalIgnoreCase)
    End Function

    ''' <summary>True when the exception means the connection to Creo is gone.</summary>
    Public Function IsDisconnected(ex As Exception) As Boolean
        If IsPfcError(ex, "XProEWasNotConnected") Then Return True
        Dim com = TryCast(ex, COMException)
        If com IsNot Nothing Then
            ' HResult is a negative Integer for failures; CUInt would overflow. VB hex literals are Integer too.
            Select Case com.HResult
                Case &H800706BA, &H800706BE, &H80010108, &H80010114
                    ' RPC server unavailable, remote procedure call failed, object disconnected, object invalid
                    Return True
            End Select
        End If
        Return False
    End Function

    ''' <summary>Wraps any exception from a Creo call. CreoException passes through unchanged.</summary>
    Public Function Translate(ex As Exception, operation As String) As CreoException
        Dim ce = TryCast(ex, CreoException)
        If ce IsNot Nothing Then Return ce

        If IsDisconnected(ex) Then
            Return New CreoException(ErrorCode.NotConnected,
                $"{operation}: the connection to Creo was lost.",
                "Check that Creo Parametric is still running, then call creo_reconnect.", Nothing, ex)
        End If

        Dim name = PfcErrorName(ex)
        If name IsNot Nothing Then
            Return New CreoException(CodeFor(name),
                $"{operation}: Creo reported {name}.", HintFor(name), Nothing, ex)
        End If

        Return New CreoException(ErrorCode.CreoError, $"{operation}: {ex.Message}", Nothing, Nothing, ex)
    End Function

    Private Function CodeFor(name As String) As ErrorCode
        Select Case name
            Case "XInvalidFileName", "XToolkitInvalidName", "XToolkitBadInputs", "XBadArgument", "XToolkitLineTooLong"
                Return ErrorCode.InvalidArgument
            Case Else
                Return ErrorCode.CreoError
        End Select
    End Function

    Private Function HintFor(name As String) As String
        Select Case name
            Case "XInvalidFileName", "XToolkitInvalidName" : Return "The name is not valid in Creo. Use letters, digits, '_' or '-' and the file extension, e.g. piston.prt."
            Case "XToolkitLineTooLong" : Return "The name is too long. Creo names have at most 31 characters."
            Case "XToolkitNotFound" : Return "The item does not exist. List the items first and use a name or ID from the list."
            Case "XToolkitBadInputs", "XBadArgument" : Return "An argument has a wrong value or type. Check the tool input."
            Case "XToolkitBadContext" : Return "Creo cannot do this in its current state (for example a dialog is open or no model is active)."
            Case "XToolkitInUse" : Return "The object is in use or locked. Close dialogs in Creo and retry."
            Case "XToolkitCantOpen", "XToolkitCantWrite" : Return "Creo could not open or write the file. Check the name and that the file is not locked."
            Case Else : Return Nothing
        End Select
    End Function

End Module
