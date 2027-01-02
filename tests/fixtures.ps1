param([string]$Directory = "$PSScriptRoot/../artifacts/fixtures")
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force $Directory | Out-Null
$base = 'https://huggingface.co/TelegramMessenger/TinyASR/resolve/cff162d1ec1a8cd3bd18ad1ac893c5718f9a4f98/models'
$models = @{
    'en.tzf.gz' = '90099a89382206519d84202a902d818cac6779187932e2b1f4571c48ba314574'
    'en-ru-uk.tzf.gz' = '5215d4e6c90b9c119f1267862d83833ba5b6ea9c28c5df4ebefe4265e26f2f53'
    'hi-mr-ur.tzf.gz' = 'e3e961db0dfb0fc7508b70015280a1e7aae97d5a458840ca08b7d475e59a94ed'
    'silero_vad.onnx.gz' = '4f4fd094f7d05a852d037c5c190c91fd2c0b87047f4f788da63ad7322e7fbc13'
    'tinylid.bin.gz' = '40237963d6012b31ac8a62a3efe887f0a1a1a07ed6dd99bf0b3e48b739029876'
}
foreach ($name in $models.Keys) {
    $path = Join-Path $Directory $name
    Invoke-WebRequest "$base/$name" -OutFile $path -MaximumRetryCount 2
    if ((Get-FileHash $path).Hash -ne $models[$name]) { throw "Invalid hash for $name" }
}

# English speech from the Coqui STT smoke test. Urdu from Google FLEURS (CC BY 4.0).
Invoke-WebRequest 'https://raw.githubusercontent.com/coqui-ai/STT/main/data/smoke_test/LDC93S1.wav' -OutFile "$Directory/en.wav"
$rows = Invoke-RestMethod 'https://datasets-server.huggingface.co/first-rows?dataset=google%2Ffleurs&config=ur_pk&split=test'
Invoke-WebRequest $rows.rows[0].row.audio[0].src -OutFile "$Directory/ur.wav"
