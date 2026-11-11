# Starts the llama.cpp inference server for Rudra AI (local only).
# Usage:  powershell -ExecutionPolicy Bypass -File .\scripts\start-model.ps1

$Root  = Split-Path -Parent $PSScriptRoot
$Model = Join-Path $Root "models\qwen3\Qwen3-0.6B-Q4_K_M.gguf"

if (-not (Test-Path $Model)) {
    Write-Error "Model not found: $Model"
    exit 1
}

# -ngl 99 => offload all layers to GPU (Vulkan / Intel Iris Xe). Set to 0 for pure CPU.
llama-server `
    --model $Model `
    --host 127.0.0.1 `
    --port 8081 `
    --ctx-size 2048 `
    --n-gpu-layers 99 `
    --threads 4 `
    --alias qwen3-0.6b
