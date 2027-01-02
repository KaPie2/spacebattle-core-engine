param(
    [string]$ServerUrl = 'http://127.0.0.1:5080',
    [string]$GameId = 'game-1',
    [long]$Generation = 0,
    [string]$ObjectId = 'ship-1'
)

$ErrorActionPreference = 'Stop'
if (!$env:GAME_CODE) { throw 'Set GAME_CODE to the player or admin code before running this demo.' }

function Receive-ResultMessage {
    param($Socket, $CancellationToken)
    $buffer = New-Object byte[] 1024
    $message = New-Object System.IO.MemoryStream
    try {
        do {
            $part = $Socket.ReceiveAsync(
                [ArraySegment[byte]]::new($buffer), $CancellationToken).GetAwaiter().GetResult()
            if ($part.MessageType -ne [System.Net.WebSockets.WebSocketMessageType]::Text) {
                throw 'Result channel closed or returned a non-text message.'
            }
            $message.Write($buffer, 0, $part.Count)
        } while (-not $part.EndOfMessage)
        [System.Text.Encoding]::UTF8.GetString($message.ToArray()) | ConvertFrom-Json
    }
    finally { $message.Dispose() }
}

$socket = [System.Net.WebSockets.ClientWebSocket]::new()
$deadline = [System.Threading.CancellationTokenSource]::new(15000)
try {
    $socket.Options.AddSubProtocol('spacebattle.results.v1')
    $address = [System.UriBuilder]::new($ServerUrl)
    $address.Scheme = if ($address.Scheme -eq 'https') { 'wss' } else { 'ws' }
    $address.Path = '/ws/results'
    $socket.ConnectAsync($address.Uri, $deadline.Token).GetAwaiter().GetResult()
    $ready = Receive-ResultMessage $socket $deadline.Token
    if ($ready.type -ne 'ready' -or $ready.version -ne 1) { throw 'Unexpected handshake.' }
    $commandId = [guid]::NewGuid().ToString('N')
    $body = @{
        gameId = $GameId
        generation = $Generation
        command = 'Move'
        arguments = @{ objectId = $ObjectId }
        commandId = $commandId
        resultChannelId = $ready.resultChannelId
    } | ConvertTo-Json -Depth 4
    $accepted = Invoke-RestMethod -Method Post -Uri "$ServerUrl/commands" `
        -Headers @{ 'X-Game-Code' = $env:GAME_CODE } -ContentType 'application/json' -Body $body -TimeoutSec 15
    Write-Output ('HTTP admission: ' + ($accepted | ConvertTo-Json -Compress))
    if (-not $accepted.accepted) { throw 'Command was not accepted.' }
    $result = Receive-ResultMessage $socket $deadline.Token
    if ($result.type -ne 'commandResult' -or $result.commandId -ne $commandId) {
        throw 'Unexpected command result.'
    }
    Write-Output ('WS execution: ' + ($result | ConvertTo-Json -Depth 4 -Compress))
    $socket.CloseAsync([System.Net.WebSockets.WebSocketCloseStatus]::NormalClosure,
        'Demo complete.', $deadline.Token).GetAwaiter().GetResult()
}
finally {
    $socket.Dispose()
    $deadline.Dispose()
}
