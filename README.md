# Ollama Monitrius

**Monitor your local AI. Understand its performance.**

A free, open-source Windows desktop monitor for Ollama, developed by DGB Labs. Track inference performance, hardware utilization, request history and GPU energy efficiency in one interface.

[![Download for Windows x64](https://img.shields.io/badge/Download-Windows_x64-238636?style=for-the-badge&logo=windows&logoColor=white)](https://github.com/DGBlabs/ollama-monitrius/releases/download/v1.0.1/OllamaMonitrius-v1.0.1-win-x64.zip)

Version 1.0.1 · 131.39 MiB · Free & Open Source

[View all releases](https://github.com/DGBlabs/ollama-monitrius/releases)

![Live monitoring](screenshots/00-live-monitoring.webp)

## Features

- CPU, GPU, RAM and VRAM monitoring; sensor availability varies by hardware.
- Loaded model details and estimated context usage.
- Live estimated generation speed and final prompt/generation throughput when reported by Ollama.
- Request history, SQLite storage, CSV export and configurable 90-day retention.
- Performance charts, GPU power and estimated energy efficiency.
- Independent local proxy with Start, Stop, Restart and Force Restart controls, configurable ports and optional Windows startup.
- Self-contained Windows x64 distribution; no separate .NET installation required.

## Getting started

1. Install and start [Ollama](https://ollama.com/).
2. Download the Windows x64 release and extract the entire archive.
3. For Ollama CLI, run in PowerShell: `$env:OLLAMA_HOST = "127.0.0.1:11435"`.
4. Run `OllamaMonitrius.exe`. Optionally create a desktop shortcut.
5. Configure your compatible AI client to use the local proxy:

| Interface | Base URL |
| --- | --- |
| OpenAI-compatible (including Qwen Code) | `http://127.0.0.1:11435/v1` |
| Native Ollama | `http://127.0.0.1:11435` |

By default, Ollama uses port 11434 and the proxy uses port 11435. Both connection ports can be configured in the Proxy tab. If the client requires an API key field for local use, a placeholder such as `ollama` can be used. Only inference requests routed through the monitor proxy contribute to request statistics. Hardware monitoring does not require routing inference through the proxy.

Closing the window hides it in the tray. Choose **Exit** to close the monitor interface. The proxy and Ollama continue running independently. Keep both executable files in the same directory.

## Proxy management

- Start, Stop and Restart the independent proxy from the Proxy tab.
- Graceful shutdown waits for active requests to finish. New requests may fail during shutdown or restart.
- Force Restart interrupts active requests and should only be used when necessary.
- Configure connection ports and copy the API URL.
- Optionally start the proxy with Windows. Manage startup permissions through Windows Startup Apps.
- View proxy process ID, uptime, CPU and memory usage.

## Quick connection test

Start Ollama and launch `OllamaMonitrius.exe`.

No changes to the default Ollama port are required.

Open PowerShell and check the monitor connection:

```powershell
Invoke-RestMethod http://127.0.0.1:11435/api/tags
```

Send a test inference request:

```powershell
Invoke-RestMethod -Uri "http://127.0.0.1:11435/api/generate" -Method Post -ContentType "application/json" -Body '{"model":"qwen3.5:9b","prompt":"Hello!","stream":false}'
```

Replace `qwen3.5:9b` with your installed model name.

Open the History tab to verify that the request was recorded.

If the connection fails, make sure Ollama and Ollama Monitrius are running and port 11435 is available.

Hardware monitoring works without changing your AI client settings. To enable inference statistics, configure your client to use the monitor proxy on port 11435.

## Understanding the metrics

Live token rates are estimates. Final generation and prompt rates are updated after a request completes, when Ollama supplies the required timing and token counts. Context usage is an estimate, not a direct measurement of KV-cache occupancy. GPU energy figures are estimates based on sampled power and may include other GPU workloads; they do not represent total system electricity consumption.

## Screenshots

### Model details
![Model details](screenshots/01-model-details.webp)

### Request history
![Request history](screenshots/02-history.webp)

### Analytics
![Analytics](screenshots/03-analytics.webp)
![Hardware charts](screenshots/04-analytics-hardware.webp)

### Energy efficiency
![Energy efficiency](screenshots/05-efficiency.webp)

### Proxy management
![Proxy management](screenshots/06-proxy.webp)

## Requirements and limitations

- Windows x64 and a running Ollama installation.
- Administrator privileges are not required for basic operation (tested on the developer's Windows 11 PC).
- PawnIO is optional. Installing it from [pawnio.eu](https://pawnio.eu/) may enable additional hardware sensors. Availability depends on hardware, drivers and system configuration.
- Other inference engines are not currently supported directly. Not all GPU configurations or Windows versions have been tested.
- Windows may display a SmartScreen warning for an unsigned downloaded executable.

## Local data

The monitor database is stored in `%LOCALAPPDATA%\OllamaMonitor\Data\monitor.db`. Keep this database private if it contains sensitive usage metadata. Moving the executable may require recreating its desktop shortcut.

## Build from source

See [REBUILD.md](REBUILD.md) for complete instructions to build both self-contained Windows x64 executables and rebuild third-party components.

## License and support

The project's own code is licensed under [MIT](LICENSE). Third-party components retain their own licenses; see [Third-party notices](THIRD_PARTY_NOTICES.md) and the `licenses/` directory.

Voluntary support: [Ko-fi — DGB Labs](https://ko-fi.com/dgb_labs). No payment is required to use the software.

Ollama Monitrius is an independent project and is not affiliated with or endorsed by Ollama.
