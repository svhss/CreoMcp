Imports System.Diagnostics
Imports System.IO
Imports CreoMcp.Core
Imports CreoMcp.Core.Dto
Imports CreoMcp.Core.Errors
Imports CreoMcp.Core.Paths
Imports CreoMcp.Core.Threading
Imports Microsoft.Extensions.Logging
Imports pfcls

''' <summary>
''' ICreoBackend on the Creo VB API (asynchronous, out-of-process COM).
''' Every COM object lives on the CreoWorker thread. This file holds the connection; the tool groups are in
''' other Partial Class files (VbApiBackend.*.vb).
''' </summary>
''' <remarks>
''' The interop types do not inherit COM base interfaces, so cast explicitly, e.g. CType(session, IpfcBaseSession).
''' </remarks>
Public NotInheritable Partial Class VbApiBackend
    Implements ICreoBackend, IDrawingReader

    Private ReadOnly _worker As CreoWorker
    Private ReadOnly _options As CreoMcpOptions
    Private ReadOnly _workFolder As WorkFolder
    Private ReadOnly _log As ILogger

    ' Touched only on the worker thread.
    Private _conn As IpfcAsyncConnection
    Private _originalCreoDirectory As String

    Public Sub New(worker As CreoWorker, options As CreoMcpOptions, workFolder As WorkFolder, log As ILogger(Of VbApiBackend))
        _worker = worker
        _options = options
        _workFolder = workFolder
        _log = log
    End Sub

    Public ReadOnly Property Name As String Implements ICreoBackend.Name
        Get
            Return "vbapi"
        End Get
    End Property

    ''' <summary>Runs work on the Creo thread with the standard timeout and error translation.</summary>
    Private Function RunAsync(Of T)(operation As String, work As Func(Of T), ct As CancellationToken, Optional args As Object = Nothing) As Task(Of T)
        Return _worker.RunAsync(operation,
            Function()
                Try
                    Return work()
                Catch ex As Exception
                    Dim translated = CreoErrors.Translate(ex, operation)
                    If translated.Error.Code = ErrorCode.NotConnected Then DropConnection()
                    Throw translated
                End Try
            End Function, _options.CallTimeout, ct, args)
    End Function

    ' ---------------------------------------------------------------- connection (worker thread only)

    ''' <summary>Returns the session, connecting first if needed. Throws NOT_CONNECTED if no Creo is running.</summary>
    Private Function Session() As IpfcBaseSession
        If _conn IsNot Nothing AndAlso Not IsAlive() Then DropConnection()
        If _conn Is Nothing Then Connect()
        Return CType(_conn.Session, IpfcBaseSession)
    End Function

    Private Function IsAlive() As Boolean
        Try
            Return _conn.IsRunning()
        Catch ex As Exception
            _log.LogInformation(ex, "Creo connection check failed")
            Return False
        End Try
    End Function

    Private Sub Connect()
        ' No Creo process: answer at once without activating the VB API COM server.
        Dim creo = Process.GetProcessesByName("xtop")
        If creo.Length = 0 Then
            Throw New CreoException(ErrorCode.NotConnected,
                "No running Creo Parametric session was found.",
                "Start Creo Parametric 12.4 and wait until it is fully open, then call creo_status again.")
        End If
        ' A connect while Creo is still starting is suspected to make it refuse every later connect.
        Dim started As DateTime? = Nothing
        For Each p In creo
            Try
                If Not started.HasValue OrElse p.StartTime > started.Value Then started = p.StartTime
            Catch ex As Exception
                _log.LogDebug(ex, "Start time of xtop {Pid} not readable", p.Id)
            End Try
        Next
        Dim wait = Core.Session.CreoStartup.SecondsToWait(started, DateTime.Now, _options.CreoStartupGraceSeconds)
        If wait > 0 Then
            _log.LogInformation("Connect postponed: Creo started at {Started:HH:mm:ss}, {Wait} s of the startup grace left", started, wait)
            Throw New CreoException(ErrorCode.NotConnected,
                $"Creo Parametric started only {_options.CreoStartupGraceSeconds - wait} s ago and may still be loading; the server does not connect yet.",
                $"Wait about {wait} s until Creo is fully open, then call creo_reconnect. Connecting during Creo's startup can make Creo refuse all connections until it is restarted.")
        End If
        Try
            ' Display, UserID, TextPath: Nothing/empty = default; connects to the one running session.
            _conn = (New CCpfcAsyncConnection()).Connect("", "", ".", _options.ConnectTimeoutSeconds)
        Catch ex As Exception
            _conn = Nothing
            _log.LogWarning("Connect to Creo failed: {Type} {Message} (HRESULT 0x{HResult:X8}); PRO_COMM_MSG_EXE={CommMsg}",
                ex.GetType().Name, ex.Message, ex.HResult, Environment.GetEnvironmentVariable("PRO_COMM_MSG_EXE"))
            If CreoErrors.IsPfcError(ex, "XToolkitAmbiguous") Then
                Throw New CreoException(ErrorCode.NotConnected,
                    "More than one Creo session is running; the server cannot choose.",
                    "Close the extra Creo sessions so that only one runs, then call creo_reconnect.", Nothing, ex)
            End If
            Dim pfcName = CreoErrors.PfcErrorName(ex)
            If pfcName IsNot Nothing AndAlso pfcName <> "XToolkitNotFound" Then
                Throw New CreoException(ErrorCode.NotConnected,
                    $"Creo is running but refused the connection ({pfcName}).",
                    "Ask the user to check the Creo window for an open dialog, then call creo_reconnect. If it keeps failing, " &
                    "Creo must be restarted (seen several times): ask the user to restart Creo and to wait until it is fully open.", Nothing, ex)
            End If
            Throw New CreoException(ErrorCode.NotConnected,
                "No running Creo Parametric session was found.",
                "Start Creo Parametric 12.4 and wait until it is fully open, then call creo_status again.", Nothing, ex)
        End Try

        _log.LogInformation("Connected to Creo")
        ' Creo writes copies and new files to its working directory, so it must be the work folder.
        Dim s = CType(_conn.Session, IpfcBaseSession)
        _originalCreoDirectory = s.GetCurrentDirectory()
        _workFolder.EnsureExists()
        s.ChangeDirectory(_workFolder.Root)
        _log.LogInformation("Creo working directory {Old} -> {New}", _originalCreoDirectory, _workFolder.Root)
    End Sub

    ''' <summary>Sets Creo's working directory back to the work folder if the user changed it meanwhile.</summary>
    Private Sub EnsureWorkDirectory(s As IpfcBaseSession)
        Dim current = Path.TrimEndingDirectorySeparator(s.GetCurrentDirectory())
        If Not String.Equals(current, _workFolder.Root, StringComparison.OrdinalIgnoreCase) Then
            _workFolder.EnsureExists()
            s.ChangeDirectory(_workFolder.Root)
            _log.LogInformation("Creo working directory was {Dir}; set back to {Root}", current, _workFolder.Root)
        End If
    End Sub

    ''' <summary>Forgets the connection without talking to Creo (used when it is already gone).</summary>
    Private Sub DropConnection()
        _conn = Nothing
        _originalCreoDirectory = Nothing
        _cells.Clear()
        _cellMaker = Nothing
    End Sub

    ''' <summary>Restores Creo's working directory and disconnects (never End: the session is the user's).</summary>
    Private Sub Disconnect()
        If _conn Is Nothing Then Return
        Try
            If _originalCreoDirectory IsNot Nothing Then
                CType(_conn.Session, IpfcBaseSession).ChangeDirectory(_originalCreoDirectory)
            End If
            _conn.Disconnect(2)
            _log.LogInformation("Disconnected from Creo")
        Catch ex As Exception
            _log.LogInformation(ex, "Disconnect failed (Creo may already be gone)")
        Finally
            DropConnection()
        End Try
    End Sub

    ' ---------------------------------------------------------------- creo_status / creo_reconnect

    Public Function GetStatusAsync(ct As CancellationToken) As Task(Of CreoStatus) Implements ICreoBackend.GetStatusAsync, IDrawingReader.GetStatusAsync
        If _worker.IsBusy Then Return Task.FromResult(BusyStatus())
        Return RunAsync("creo_status", AddressOf BuildStatus, ct)
    End Function

    Public Async Function ReconnectAsync(ct As CancellationToken) As Task(Of CreoStatus) Implements ICreoBackend.ReconnectAsync
        Return Await RunAsync("creo_reconnect",
            Function()
                Disconnect()
                Return BuildStatus()
            End Function, ct)
    End Function

    Private Function BuildStatus() As CreoStatus
        Dim s As IpfcBaseSession
        Try
            s = Session()
        Catch ex As CreoException When ex.Error.Code = ErrorCode.NotConnected
            Return New CreoStatus With {
                .Backend = Name, .Connected = False, .WorkFolder = _workFolder.Root,
                .Hint = ex.Error.Message & " " & ex.Error.Hint}
        End Try

        Dim exe = FindCreoExecutable()
        Return New CreoStatus With {
            .Backend = Name,
            .Connected = True,
            .WorkFolder = _workFolder.Root,
            .CreoWorkingDirectory = s.GetCurrentDirectory(),
            .CreoVersion = exe?.Version,
            .CreoExecutable = exe?.Path,
            .ActiveModel = ActiveModel(s)?.FileName,
            .OpenModelCount = OpenModelCount(s)}
    End Function

    Private Function BusyStatus() As CreoStatus
        Return New CreoStatus With {
            .Backend = Name, .Connected = True, .WorkFolder = _workFolder.Root,
            .Busy = True, .BusyWith = _worker.BusyWith,
            .Hint = "An earlier Creo call timed out and is still running. Check the Creo window for a dialog."}
    End Function

    Private Shared Function OpenModelCount(s As IpfcBaseSession) As Integer
        Try
            Dim models = s.ListModels()
            If models Is Nothing Then Return 0
            Return models.Count
        Catch ex As Exception When CreoErrors.IsPfcError(ex, "XToolkitNotFound")
            Return 0 ' ListModels throws NotFound on an empty session
        End Try
    End Function

    ''' <summary>
    ''' The VB API has no call for the Creo version (item 7),
    ''' so read the file version of the running xtop.exe.
    ''' </summary>
    Private Function FindCreoExecutable() As (Path As String, Version As String)?
        Try
            For Each p In Process.GetProcessesByName("xtop")
                Using p
                    Dim file = p.MainModule?.FileName
                    If file Is Nothing Then Continue For
                    Dim info = FileVersionInfo.GetVersionInfo(file)
                    Return (file, If(info.ProductVersion, info.FileVersion))
                End Using
            Next
        Catch ex As Exception
            _log.LogDebug(ex, "Could not read xtop.exe version")
        End Try
        Return Nothing
    End Function

    Public Sub Dispose() Implements IDisposable.Dispose
        Try
            _worker.RunAsync("disconnect", AddressOf Disconnect, TimeSpan.FromSeconds(5)).Wait(TimeSpan.FromSeconds(6))
        Catch ex As Exception
            _log.LogInformation(ex, "Disconnect on shutdown failed")
        End Try
    End Sub

End Class
