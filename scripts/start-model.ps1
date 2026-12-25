# Starts the llama.cpp inference server for Rudra AI (local only).
# For trying a model on its own: the API starts and stops its own llama-server on the same port,
# so close this one before you load a model in the console.
# Usage:
#   powershell -ExecutionPolicy Bypass -File .\scripts\start-model.ps1
#   powershell -ExecutionPolicy Bypass -File .\scripts\start-model.ps1 -Model models\gemma3\gemma-3-12b-it-Q4_K_M.gguf
#   powershell -ExecutionPolicy Bypass -File .\scripts\start-model.ps1 -Model models\qwen3\Qwen3-8B-Q4_K_M.gguf -ContextSize 4096

param(
    [string]$Model = "models\qwen3\Qwen3-0.6B-Q4_K_M.gguf",
    [int]$ContextSize = 2048,
    [int]$GpuLayers = 99,
    [int]$Threads = 4
)

$Root      = Split-Path -Parent $PSScriptRoot
$ModelPath = if ([System.IO.Path]::IsPathRooted($Model)) { $Model } else { Join-Path $Root $Model }
$Alias     = [System.IO.Path]::GetFileNameWithoutExtension($ModelPath).ToLowerInvariant()

if (-not (Test-Path $ModelPath)) {
    Write-Error "Model not found: $ModelPath"
    exit 1
}

if (Get-NetTCPConnection -LocalPort 8081 -State Listen -ErrorAction SilentlyContinue) {
    Write-Error "Port 8081 is already in use, probably by another llama-server. Close it and try again."
    exit 1
}

# One request at a time and a small prompt cache: llama-server's own defaults can use 8 GB more memory.
# -ngl 99 => offload all layers to GPU (Vulkan / Intel Iris Xe). Set to 0 for pure CPU.
llama-server `
    --model $ModelPath `
    --host 127.0.0.1 `
    --port 8081 `
    --ctx-size $ContextSize `
    --n-gpu-layers $GpuLayers `
    --threads $Threads `
    --parallel 1 `
    --cache-ram 512 `
    --ctx-checkpoints 3 `
    --alias $Alias
