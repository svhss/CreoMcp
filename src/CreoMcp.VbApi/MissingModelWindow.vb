Option Strict On
Option Explicit On

Imports System.Runtime.InteropServices
Imports System.Text
Imports System.Threading
Imports Microsoft.Extensions.Logging

''' <summary>
''' Closes Creo's "Message" window while a drawing is opened. Creo shows it when a model is missing, and the call does not
''' return until someone closes it. The user allowed this (2026-12-23) for this window only.
''' It is asked to close, as with its X; no button is pressed, so it never answers a question with yes.
''' </summary>
Friend NotInheritable Class MissingModelWindow
    Implements IDisposable

    Private Const Title As String = "Message"
    Private Const WmClose As UInteger = &H10

    Private ReadOnly _processId As Integer
    Private ReadOnly _log As ILogger
    Private ReadOnly _before As HashSet(Of IntPtr)
    Private ReadOnly _timer As Timer
    Private _closed As Integer

    ''' <summary>Starts to watch. A window that is already open is not touched: it does not belong to this call.</summary>
    Public Sub New(processId As Integer, log As ILogger, Optional everyMs As Integer = 2000)
        _processId = processId
        _log = log
        _before = Find(processId).ToHashSet()
        _timer = New Timer(Sub() Look(), Nothing, everyMs, everyMs)
    End Sub

    ''' <summary>How many windows it asked to close.</summary>
    Public ReadOnly Property Closed As Integer
        Get
            Return Volatile.Read(_closed)
        End Get
    End Property

    Private Sub Look()
        For Each window In Find(_processId)
            If _before.Contains(window) Then Continue For
            _log.LogWarning("Closing Creo's window ""{Title}"": a model of the drawing is missing", Title)
            If PostMessage(window, WmClose, IntPtr.Zero, IntPtr.Zero) Then Interlocked.Increment(_closed)
        Next
    End Sub

    Private Shared Function Find(processId As Integer) As List(Of IntPtr)
        Dim result As New List(Of IntPtr)
        EnumWindows(
            Function(window, unused)
                Dim owner As UInteger = 0
                Dim thread = GetWindowThreadProcessId(window, owner)
                If owner = CUInt(processId) AndAlso IsWindowVisible(window) Then
                    Dim text As New StringBuilder(64)
                    Dim length = GetWindowText(window, text, text.Capacity)
                    If text.ToString() = Title Then result.Add(window)
                End If
                Return True
            End Function, IntPtr.Zero)
        Return result
    End Function

    Public Sub Dispose() Implements IDisposable.Dispose
        Using done As New ManualResetEvent(False)
            If _timer.Dispose(done) Then done.WaitOne(TimeSpan.FromSeconds(5))
        End Using
    End Sub

    Private Delegate Function EnumWindowsProc(window As IntPtr, param As IntPtr) As Boolean

    <DllImport("user32.dll")> Private Shared Function EnumWindows(callback As EnumWindowsProc, param As IntPtr) As Boolean
    End Function
    <DllImport("user32.dll")> Private Shared Function GetWindowThreadProcessId(window As IntPtr, ByRef processId As UInteger) As UInteger
    End Function
    <DllImport("user32.dll")> Private Shared Function IsWindowVisible(window As IntPtr) As Boolean
    End Function
    <DllImport("user32.dll", CharSet:=CharSet.Unicode)> Private Shared Function GetWindowText(window As IntPtr, text As StringBuilder, max As Integer) As Integer
    End Function
    <DllImport("user32.dll", CharSet:=CharSet.Unicode)> Private Shared Function PostMessage(window As IntPtr, message As UInteger, w As IntPtr, l As IntPtr) As Boolean
    End Function

End Class
