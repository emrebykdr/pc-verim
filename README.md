# PC Verim

[Türkçe](README.tr.md)

A Windows desktop app that shows what is filling your disk, what is wasting RAM and CPU, and what is out of date, then helps you fix it. Built with C#, WPF and .NET 10.

The interface is in Turkish.

## Download

Get `PcVerim.exe` from the [Releases](../../releases) page. There is nothing to install, but you need the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0). If it is missing, Windows shows a download link the first time you open the app.

Tested on Windows 11.

The app starts as a normal user. Cleaning the Windows Temp folder and the Windows Update cache, and changing service settings, need admin rights. Use the **Yönetici olarak aç** (run as administrator) button in the bottom-left corner for those.

## Build from source

Requires the .NET 10 SDK.

```powershell
dotnet publish -c Release -r win-x64 -p:SelfContained=false -p:PublishSingleFile=true -p:DebugType=none -o publish
.\publish\PcVerim.exe
```

## What it does

| Page | What it does |
|---|---|
| Overview | Live CPU, RAM, disk and power status, a hardware summary, and a prioritized to-do list: power plan, single-channel RAM, full disk, old drivers, faulty devices, startup load |
| Assistant | Optional, uses Claude. **Free up space** goes through installed apps, picks the ones you probably don't need and asks about each one before removing it. **RAM and CPU** builds a to-do list for your machine and applies steps like disabling a startup program, switching a service to manual, changing the power plan or ending a process with one click. **Chat** answers free-form questions about your PC |
| Storage | **Quick clean** for temp files and browser and developer caches (npm, pip, uv, NuGet, Gradle). **Disk analysis** shows where the space goes as a folder tree and lists files over 50 MB. **Project junk** finds folders that can be rebuilt, like node_modules, bin/obj, .venv and build |
| Apps | Every installed program with size, install date, last used date and a removal suggestion |
| Processes | Live CPU and RAM use grouped by program, ending processes, shutting down WSL |
| Startup | Turn startup programs on and off, using the same method as Task Manager |
| Services | Non-Microsoft services that start automatically, with a one-click switch to manual start |
| Drivers | Graphics driver age, devices with errors, driver updates waiting in Windows Update, and the full driver list |

## The assistant

The assistant is optional. Every other page works without it. You pick one of two ways to connect in Assistant → Settings:

- **Claude Code (subscription):** if Claude Code is installed, the app runs it headless (`claude -p --safe-mode --tools ""`) with the Claude account you are signed in to, so no API key is needed. `--safe-mode` skips your own plugins and hooks, and `--tools ""` stops the model from using any tools. Versions older than 2.1.280 don't know the newest model, so the app falls back to the CLI's `opus` model and suggests running `claude update`.
- **API key:** create one at console.anthropic.com → API Keys. The key is encrypted with DPAPI for your Windows account and stored in `%LOCALAPPDATA%\PcVerim\settings.json`. The `ANTHROPIC_API_KEY` environment variable also works.

How it behaves:

- It uses `claude-opus-5-5` and asks for structured JSON. The model can only refer to items by the IDs the app gives it (a0, p3, s2 and so on).
- The model never deletes or changes anything itself. Every removal and setting change is done by the app's own code after you approve it. System components and processes Windows needs are never suggested.
- What gets sent: app names, sizes and dates, running program names, startup and service lists, hardware info, and the optional note you write about how you use the PC. Folder paths and file contents are not sent.
- Code: `Services/Ai/` (ClaudeAssistant, ClaudeCliAssistant, MachineContext, AiSettings) and `Views/AssistantView`.

## Safety

- Nothing is deleted without asking. Every clean-up shows how much space it will free and waits for confirmation.
- Quick clean only empties cache folders and skips files in use. In temp folders it leaves anything changed in the last 24 hours.
- Files deleted from disk analysis go to the Recycle Bin. Files inside Windows and Program Files, and the page and hibernation files, can't be deleted.
- Project junk is deleted permanently, because folders like node_modules are often too big for the Recycle Bin. Source files are never touched.
- Disabling a startup program doesn't remove it, and you can turn it back on at any time.
- Processes Windows needs to run can't be ended.

## Project layout

```
Helpers/   P/Invoke, WMI, file operations, formatting
Services/  Data collection and the rule-based advisor (Advisor.cs)
Views/     Pages
Themes/    Dark theme
```

## License

[MIT](LICENSE)
