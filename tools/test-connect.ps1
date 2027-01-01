# Manual VB API connection test, independent of the MCP server.
# Run it from a PowerShell window opened from the Start menu (not from inside the Claude app), with Creo open:
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\test-connect.ps1
# It only connects, reads the working directory, and disconnects. It changes nothing in Creo.
"PRO_COMM_MSG_EXE = $env:PRO_COMM_MSG_EXE"
"64-bit process   = $([Environment]::Is64BitProcess)"
try {
    $factory = New-Object -ComObject 'pfcls.pfcAsyncConnection'
    $conn = $factory.Connect('', '', '.', 10)
    "CONNECTED. Creo working directory: $($conn.Session.GetCurrentDirectory())"
    $conn.Disconnect(2)
    'Disconnected.'
} catch {
    "FAILED: $($_.Exception.Message)"
}
Read-Host 'Press Enter to close'
