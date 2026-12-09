<p align="center"><img src="assets/logo-128.png" width="96" alt="Shanyraq"></p>

# Shanyraq

Shanyraq (шаңырақ — the crown of a yurt, under which everyone gathers) is a classroom tool for a school
computer lab on one LAN or Wi-Fi network. The teacher sees every student PC with a live thumbnail and can:

- send files (button or drag & drop onto the window); they land in `Desktop\Мұғалімнен келген файлдар`
- view one screen, or all screens at once (live grid with speed/quality presets, fps and bandwidth)
- take remote control of a PC (mouse, keyboard, Unicode text)
- list a PC's open applications, close them, and add them to a ban list
- turn on "тұрақты бақылау": the students' agents close banned applications every 5 seconds
- send a message that pops up on the students' screens
- chat with each PC separately: students answer from a small window by the tray
- lock, shut down, restart, and wake up PCs with Wake-on-LAN

The UI is in Kazakh. Students' computers need no setup apart from the agent.

![Teacher main window](docs/screenshots/teacher-main.png)

| All screens | Open applications | Student agent setup |
|---|---|---|
| ![](docs/screenshots/teacher-screens.png) | ![](docs/screenshots/teacher-processes.png) | ![](docs/screenshots/agent-setup.png) |

## Use

1. On each student PC run `Shanyraq.Agent.exe` once. Enter the cabinet, the PC number and the cabinet
   password. The agent then runs in the tray and starts with Windows (`HKCU\…\Run\Shanyraq`).
   Its tray menu (settings, exit) asks for the cabinet password.
2. On the teacher PC run `Shanyraq.Teacher.exe` and enter the same cabinet and password.
   Students appear within a few seconds.
3. Optional, for Wake-on-LAN: run `wol_setup.bat` as administrator on each student PC (enables
   wake on magic packet and turns off Fast Startup) and enable Wake-on-LAN in the BIOS.
   A PC must have been seen online once so the teacher learns its MAC address.

Requirements: Windows 10/11 x64, all PCs in one subnet, clocks within one minute of each other
(requests are signed with the cabinet password and a timestamp). Ports: UDP 50506 (discovery) and
TCP 50505 (commands) must be allowed on the students' firewall; TCP 50507 on the teacher PC makes chat
replies instant (optional, see Chat).

Config is stored in `%USERPROFILE%\.shanyraq.json`. On first start an existing `.synyp_zhelisi.json`
from the earlier version is read as a migration source; the network protocol is unchanged, so old and
new versions work with each other.

## Chat

Each student card has a chat button (with an unread badge). It opens a chat window for that PC: history with
times, a text box, Enter sends and Shift+Enter makes a new line. Several chat windows can be open at once; the
toolbar's «Хабарлама» still sends a one-way popup to many PCs. History is kept per cabinet and PC in
`%APPDATA%\Shanyraq\chat` (last 200 lines per PC).

On the student PC the teacher's line opens a small window above the tray (it does not take the keyboard
focus); the student answers there. The tray item «Мұғалімге жазу» starts a chat, if the teacher allows it:
Баптаулар → «Оқушыларға жазуға рұқсат» (on by default). Agents from before this version still receive the
lines as a popup, and the chat window says they cannot reply. Replies go to TCP 50507 on the teacher PC; if
its firewall blocks that port they are collected through the student port within a few seconds instead
(details in [docs/PROTOCOL.md](docs/PROTOCOL.md#3a-chat-two-way-per-pc)).

| Teacher | Student |
|---|---|
| ![](docs/screenshots/chat-teacher.png) | ![](docs/screenshots/chat-student.png) |

## Themes

Баптаулар → ТАҚЫРЫП. Clicking a swatch previews it live; Сақтау keeps it (stored as `"theme"` in `~/.shanyraq.json`), Бас тарту restores the previous one.

| | |
|---|---|
| **Шаңырақ** (default): warm graphite, brass | **Киіз**: light felt, terracotta |
| ![](docs/screenshots/theme-shanyraq.png) | ![](docs/screenshots/theme-kiiz.png) |
| **Түн**: dark slate, muted teal | **Дала**: light steppe, olive |
| ![](docs/screenshots/theme-tun.png) | ![](docs/screenshots/theme-dala.png) |

**Жүйе** follows the Windows light/dark setting (Шаңырақ / Киіз) and switches when it changes. The student agent always follows the system setting. Every palette (`src/Shanyraq.Teacher/Themes/*.xaml`) defines the same keys, and the text colours meet WCAG AA contrast. `--theme <id>` overrides the saved theme for one run.

## Build

.NET SDK 9 on Windows:

```powershell
dotnet build Shanyraq.sln -c Release
dotnet test  Shanyraq.sln -c Release
# self-contained single-file executables into .\publish
dotnet publish src/Shanyraq.Teacher -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o publish
dotnet publish src/Shanyraq.Agent   -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o publish
```

Useful switches:

| app | switch | effect |
|---|---|---|
| Teacher | `--demo` | fake classroom, no network, nothing saved |
| Teacher | `--screenshot file.png [--view main\|wall\|procs\|chat]` | render a window to PNG and exit (used for the screenshots above) |
| Teacher, Agent | `--config file.json` | use another config file |
| Agent | `--no-autostart` | do not touch the `Run` registry key |
| Agent | `--save-dir dir` | where received files are saved |
| Agent | `--quiet` | no popups, no Explorer, power commands ignored (testing) |
| Agent | `--screenshot file.png` | render the setup window and exit |
| Agent | `--screenshot-chat file.png` | render the chat window with sample lines and exit |
| Agent | `--tcp-port n`, `--udp-port n` | other ports (tests; a teacher only reaches the defaults) |
| Agent | `--echo-chat` | answer every teacher chat line with `echo: …` (tests) |

## Architecture

```
Shanyraq.sln
├─ src/Shanyraq.Core          class library, no UI
│    Wire.cs            constants, HMAC-SHA256 signing/verification, lenient JSON readers
│    Framing.cs         newline-terminated JSON header + raw payload framing
│    TeacherClient.cs   UDP discovery and every TCP command (file, screen, procs, kill, policy, msg, chat, input, power)
│    Chat.cs            chat messages, teacher-side reply listener, per-PC JSON-lines history
│    StudentServer.cs   UDP responder + async TCP server; side effects go through IStudentHost
│    Config.cs          shared JSON config (keeps unknown keys, migrates the previous config file)
│    Models.cs          shared records, UI presets, protected process names, local IP/MAC, Wake-on-LAN
├─ src/Shanyraq.Agent         WinForms tray app (student)
│    ScreenCapture.cs   DXGI Desktop Duplication (Vortice), GDI fallback, reused bitmaps,
│                       cached JPEG returned when the screen has not changed
│    InputInjector.cs   SendInput: mouse, wheel, virtual keys, Unicode characters
│    AgentHost.cs       IStudentHost: processes, kill, ban-list enforcement, notices, power
│    Ui.cs, Program.cs  setup window, message popup, "teacher is controlling" banner, tray, autostart
├─ src/Shanyraq.Teacher       WPF app (teacher), own theme in Theme.xaml
│    Classroom.cs       discovery loop, thumbnails, targets, demo-aware operations
│    MainWindow         student cards and actions
│    ScreenWindow       single screen view and remote control
│    WallWindow         all screens grid
│    ProcessesWindow    open applications, close, ban
├─ tests/Shanyraq.Core.Tests  xUnit: signing vectors, framing, config, loopback client ↔ server
├─ assets/                    logo.svg, PNGs, shanyraq.ico (tools/render_logo.py renders them)
└─ docs/PROTOCOL.md           exact wire protocol
```

Everything is async: no network call runs on a UI thread.
