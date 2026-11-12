param([Parameter(Mandatory = $true)][string]$ModeFile)
$ErrorActionPreference = 'Stop'
$listener = [Net.HttpListener]::new()
$listener.Prefixes.Add('http://127.0.0.1:45432/')
$listener.Start()
Write-Host 'Serving Pixel Identity smoke fixture at http://127.0.0.1:45432/pauth (loopback only).'
Write-Host 'Press Ctrl+C to stop.'
$pages = @{
    '/pauth' = '<!doctype html><html><head><meta charset="utf-8"><title>Pixel Identity</title></head><body><main><h1>Pixel Identity</h1><a href="/register">Register</a></main></body></html>'
}
try {
    while ($listener.IsListening) {
        $context = $listener.GetContext()
        try {
            $path = $context.Request.Url.AbsolutePath
            if ($path -eq '/register') {
                $mutation = if ((Get-Content -LiteralPath $ModeFile -Raw).Trim() -eq 'wrong') { "this.value='wrong@example.invalid';" } else { '' }
                $pages[$path] = "<!doctype html><html><head><meta charset=`"utf-8`"><title>Register</title></head><body><main><h1>Register</h1><label>Email <input name=`"Input.Email`" type=`"email`" oninput=`"$mutation`"></label></main></body></html>"
            }
            if (-not $pages.ContainsKey($path)) { $context.Response.StatusCode = 404 }
            else {
                $context.Response.ContentType = 'text/html; charset=utf-8'
                $bytes = [Text.Encoding]::UTF8.GetBytes($pages[$path])
                $context.Response.ContentLength64 = $bytes.Length
                $context.Response.OutputStream.Write($bytes, 0, $bytes.Length)
            }
        } finally { $context.Response.OutputStream.Close() }
    }
} finally { $listener.Stop(); $listener.Close() }
