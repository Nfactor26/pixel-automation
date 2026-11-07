param([ValidateSet('normal','exact-extra','regex-prefix','regex-nonascii','regex-valid-lower','busy-stuck','disabled-submit')][string]$Variant = 'normal')
$ErrorActionPreference = 'Stop'
$listener = [Net.HttpListener]::new()
$listener.Prefixes.Add('http://127.0.0.1:4173/')
$listener.Start()
$page = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot 'index.html'))
Write-Host "Serving the Pixel Playwright fixture at http://127.0.0.1:4173/ (variant: $Variant)"
Write-Host 'Press Ctrl+C to stop.'
try {
    while ($listener.IsListening) {
        $context = $listener.GetContext()
        try {
            if ($context.Request.Url.AbsolutePath -ne '/') {
                $context.Response.StatusCode = 404
            } else {
                $html = [IO.File]::ReadAllText($page)
                switch ($Variant) {
                    'exact-extra' { $html = $html.Replace('<p id="status-exact">Order [42]</p>', '<p id="status-exact">prefix Order [42] suffix</p>') }
                    'regex-prefix' { $html = $html.Replace('<p id="status-pattern">ORDER 9</p>', '<p id="status-pattern">prefix Order 42 suffix</p>') }
                    'regex-nonascii' { $html = $html.Replace('<p id="status-pattern">ORDER 9</p>', '<p id="status-pattern">Order ９</p>') }
                    'regex-valid-lower' { $html = $html.Replace('<p id="status-pattern">ORDER 9</p>', '<p id="status-pattern">order 9</p>') }
                    'busy-stuck' { $html = $html.Replace('}, 1200);', '}, 5000);') }
                }
                $bytes = [Text.Encoding]::UTF8.GetBytes($html)
                $context.Response.ContentType = 'text/html; charset=utf-8'
                $context.Response.ContentLength64 = $bytes.Length
                $context.Response.OutputStream.Write($bytes, 0, $bytes.Length)
            }
        } finally {
            $context.Response.OutputStream.Close()
        }
    }
} finally {
    $listener.Stop()
    $listener.Close()
}
