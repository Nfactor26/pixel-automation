$ErrorActionPreference = 'Stop'
$listener = [Net.HttpListener]::new()
$listener.Prefixes.Add('http://127.0.0.1:4174/')
$listener.Start()
$page = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'index.html'))
Write-Host 'Workshop Desk fixture: http://127.0.0.1:4174/'
Write-Host 'Loopback only. Press Ctrl+C to stop.'
try {
    while ($listener.IsListening) {
        $context = $listener.GetContext()
        try {
            if ($context.Request.Url.AbsolutePath -ne '/') {
                $context.Response.StatusCode = 404
            } else {
                $bytes = [Text.Encoding]::UTF8.GetBytes($page)
                $context.Response.ContentType = 'text/html; charset=utf-8'
                $context.Response.ContentLength64 = $bytes.Length
                $context.Response.OutputStream.Write($bytes, 0, $bytes.Length)
            }
        } finally { $context.Response.OutputStream.Close() }
    }
} finally { $listener.Stop(); $listener.Close() }
