# Shanyraq (formerly «Сынып желісі») — wire protocol (v0.9)

This document describes the network protocol exactly as implemented by the legacy
Python version (`synyp_zhelisi.py`, v0.9.1, wire version string `"0.9"`).
The C# rewrite (`Shanyraq.Core`) implements the same bytes in both directions, so

* the new C# teacher can drive old Python students, and
* an old Python teacher can drive new C# students.

Two roles exist:

| Role    | Python                  | C#                  | Listens on                  |
|---------|-------------------------|---------------------|-----------------------------|
| student | `synyp_zhelisi student` | `Shanyraq.Agent.exe`   | UDP 50506 and TCP 50505     |
| teacher | `synyp_zhelisi teacher` | `Shanyraq.Teacher.exe` | nothing (client only)       |

All JSON is UTF-8. The Python teacher emits JSON with `ensure_ascii=True` (non-ASCII as `\uXXXX`)
and `", "` / `": "` separators; receivers must not depend on whitespace or on escaping.
The C# side also escapes non-ASCII in headers it sends.

## 1. Authentication (shared by UDP and TCP)

Every request carries the cabinet name and a signature:

```
ts  = int(unix_time_seconds)
sig = hex( HMAC-SHA256( key = utf8(password), msg = utf8(cab + "|" + str(ts)) ) )   # lowercase hex, 64 chars
```

`str(ts)` is the decimal text of the JSON number exactly as it appears (the Python teacher always sends an integer).

The student accepts a request when **all** hold:

1. `request.cab == config.cab` (exact, case-sensitive string compare),
2. `abs(now - ts) < 60` seconds (clocks of teacher and students must be within one minute),
3. `sig` equals the expected signature (constant-time compare).

Test vectors (computed with the Python `sign()`):

| pw          | cab         | ts         | sig |
|-------------|-------------|------------|-----|
| `secret`    | `214`       | 1700000000 | `36489f82883b85ab0ccdbf0788ed9d06a2d4854bcb352c6a8fbb27d1447f40f4` |
| `Құпия-сөз` | `Кабинет 7` | 1765280000 | `3287ebb5f997651129a2bd68f72ad9dab6ed4d22a99ce892cb155730ce6d0777` |

## 2. Discovery — UDP port 50506

Teacher → broadcast `255.255.255.255:50506` (socket with `SO_BROADCAST`), one datagram:

```json
{"t": "discover", "cab": "214", "ts": 1700000000, "sig": "<hex>"}
```

The student (bound to `0.0.0.0:50506`, `SO_REUSEADDR`) verifies `t == "discover"`, the cabinet and the
signature, and replies **unicast to the sender's address/port** with:

```json
{"t": "here", "pc": 7, "ip": "192.168.1.27", "mac": "22:e1:5d:ab:37:ff",
 "pol": false, "app": "Document1 - Word", "ver": "0.9"}
```

| field | type   | meaning |
|-------|--------|---------|
| `t`   | string | always `"here"` |
| `pc`  | int    | PC number from student config |
| `ip`  | string | student's primary IPv4 (the local address used to route to 10.255.255.255). Informational: the Python teacher keys students by the datagram's *source* address, not by this field |
| `mac` | string | MAC of the machine, lowercase hex, colon-separated (Python: `uuid.getnode()`); used for Wake-on-LAN |
| `pol` | bool   | `true` when the banned-app policy is on **and** the ban list is non-empty |
| `app` | string | title of the foreground window, stripped, max 80 chars (`""` if unknown) |
| `ver` | string | wire version. Python teacher compares it with its own `"0.9"`: a mismatch shows "⚠ ескі нұсқа" and blocks remote control. The C# agent therefore reports `"0.9"` |

Invalid/unauthenticated datagrams are silently ignored. The teacher listens for replies for 1.5 s
(Python) and repeats the scan every 5 s; a student is "online" if it answered within the last 15 s.

### Wake-on-LAN

Not part of the student protocol. The teacher sends a magic packet
(`FF×6` followed by the 6 MAC bytes ×16, 102 bytes) to `255.255.255.255` and to the `/24`
broadcast of its own primary IP (`a.b.c.255`), each to UDP ports 9 and 7.
MACs come from earlier `here` replies (persisted in the teacher config under `known`).

## 3. Commands — TCP port 50505

One TCP connection per command. The teacher connects, sends a single header line, optionally a payload,
then reads the reply. The student closes the connection after replying.

### Header

```
<JSON object>\n
```

The header is read byte by byte until `\n` (max 65536 bytes). Fields:

```json
{"cab": "214", "ts": 1700000000, "sig": "<hex>", "cmd": "<command>", ...extra fields}
```

`cmd` defaults to `"file"` when absent. If the cabinet/signature check fails the student replies
`NO\n` and closes. Unknown commands, malformed headers and exceptions: the student closes without a reply.
Student socket timeout is 30 s.

### Reply styles

* **ack** — the ASCII bytes `OK\n`. The Python teacher reads up to 8 bytes and checks `startswith(b"OK")`.
* **blob** — `OK <size>\n` followed by exactly `<size>` bytes. The teacher reads the line, requires
  exactly two whitespace-separated tokens with the first being `OK`, then reads `size` bytes.
  A size of `0` is treated as failure by the teacher.

### Command table

| `cmd`      | extra header fields | payload after header | reply |
|------------|---------------------|----------------------|-------|
| `file`     | `name` (string; only basename is used), `size` (int bytes) | exactly `size` raw bytes | ack `OK\n` after the whole file is written; if the connection ends early the partial file is deleted and nothing is sent |
| `screen`   | `small` (bool), `w` (int max width, `0` = native), `q` (int JPEG quality) | — | blob: JPEG image |
| `procs`    | — | — | blob: UTF-8 JSON array `[{"pid": int, "name": str, "title": str}, ...]` |
| `kill`     | `pids` (int list), `names` (string list) | — | blob: `{"killed": n}` |
| `policy`   | `on` (bool), `names` (string list) | — | blob: `{"ok": 1}` |
| `msg`      | `text` (string) | — | blob: `{"ok": 1}` |
| `input`    | `events` (list of event objects, see below) | — | blob: `{"ok": n}` (n = events processed) |
| `shutdown` | — | — | ack, then `shutdown /s /t 5` |
| `restart`  | — | — | ack, then `shutdown /r /t 5` |
| `lock`     | — | — | ack, then `LockWorkStation` |

#### `file`
Saved to `%USERPROFILE%\Desktop\Мұғалімнен келген файлдар\<basename>`. If the name exists, ` (1)`, ` (2)`…
is inserted before the extension. Student shows "Мұғалім файл жіберді" and opens Explorer with the file selected.
Teacher timeouts: connect 5 s, reply 20 s after the last byte.

#### `screen`
Captures the **primary** monitor.
* `small: true` — thumbnail fitting 640×360 (aspect kept), quality 60, chroma 4:2:0. `w`/`q` ignored.
* otherwise — `w = int(w)`, `q = clamp(int(q), 30, 95)`. If `0 < w < native width`, the image is
  downscaled to width `max(w, 320)` (aspect kept). Chroma subsampling 4:4:4 if `q >= 80`, else 4:2:0.
* defaults when fields are absent: `w = 1280`, `q = 70`.

Presets used by the teacher UI:

| UI label | `w` | `q` |
|----------|-----|-----|
| Жылдам | 960 | 50 |
| Орташа | 1280 | 70 |
| Жоғары (Full HD) | 1920 | 85 |
| Толық өлшем | 0 | 92 |

The "all screens" mosaic asks `w = clamp(tile_width × scale, 320, 1920)` with
scale/quality presets Жеңіл (0.9, 40), Орташа (1.25, 55), Жоғары (1.8, 70).

#### `procs`
Processes that have a non-empty main window title, excluding protected names (case-insensitive, without `.exe`):
`explorer svchost csrss winlogon lsass services system dwm smss wininit python pythonw applicationframehost
searchhost shellexperiencehost textinputhost startmenuexperiencehost runtimebroker ctfmon sihost fontdrvhost
registry idle securityhealthsystray taskhostw` (the C# agent also protects its own process).
`name` is the process name without `.exe`.

#### `kill`
* each pid is killed (with its tree) **only if** it is currently in the `procs` list; counts successes;
* each name is normalised (basename, lowercase, trailing `.exe` removed); empty or protected names are skipped;
  all processes `<name>.exe` are killed with their trees; counts 1 per name if anything was killed.

#### `policy`
Replaces the student's ban policy: `on = bool(on)`,
`ban = unique(normalised names) - protected - {""}`. Persisted in the student config under
`"policy": {"on": bool, "ban": [...]}`. When `on` and `ban` is non-empty, every 5 s the student kills
any running `<name>.exe` and shows "«name» бағдарламасына тыйым салынған. Ол жабылды." (at most once per
60 s per name). The teacher re-pushes the policy to every student that comes online while its own
`enforce` flag is set, and after the ban list is edited.

#### `msg`
`text` truncated to 600 characters; shown topmost as "💬 Мұғалімнен хабарлама" with a "Түсінікті" button.

#### `input`
At most the first 80 events are processed. Coordinates are normalised to `[0,1]` of the primary screen
and mapped to `(x × (W−1), y × (H−1))` in physical pixels.

| event | fields | action |
|-------|--------|--------|
| `{"t":"move","x":f,"y":f}` | | set cursor position |
| `{"t":"down"/"up","b":"l"/"r"/"m","x":f,"y":f}` | `x`,`y` optional | move (if `x` present) then press/release the button |
| `{"t":"wheel","d":int}` | | wheel by `d` (Windows units, 120 per notch) |
| `{"t":"vk","k":int,"down":bool}` | | virtual-key `k & 255` press/release; extended flag for VK 0x21–0x28, 0x2D, 0x2E, 0x5B, 0x5C, 0x6F, 0x90 |
| `{"t":"char","c":str}` | | type the first character of `c` as a Unicode keystroke (BMP only) |

The teacher sends printable characters (no Ctrl/Alt held) as `char`, everything else as `vk`
(Windows virtual-key codes), batches up to 60 queued events per request, coalesces consecutive
`move`s and throttles moves to 25/s. On close it sends `vk up` for every key still held.
The student shows the red banner "🖱 Мұғалім компьютерді басқарып жатыр" for 4 s after the latest input
(refreshed at most once per second).

## 4. Configuration file

Not part of the wire protocol, but the same keys are used by both versions. Shanyraq uses
`%USERPROFILE%\.shanyraq.json`; if it does not exist, the legacy `%USERPROFILE%\.synyp_zhelisi.json`
is read once as a migration source (it is never modified). One file is shared by both roles on a machine:

```json
{
  "student":  {"cab": "214", "pc": 7, "pw": "secret"},
  "policy":   {"on": true, "ban": ["steam", "discord"]},
  "teacher":  {"cab": "214", "pw": "secret"},
  "known":    {"192.168.1.27": {"pc": 7, "mac": "22:e1:5d:ab:37:ff"}},
  "blocklist": ["steam", "discord"],
  "enforce":  true
}
```

The legacy Python teacher also stored license keys/stamps (`license`, `st_t0`, `st_t1`); the C# version
ignores them but preserves unknown keys when it rewrites the file.

## 5. Autostart

`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`. The legacy Python agent wrote the value
`SynypZhelisi` = `"<exe>" student`. The Shanyraq agent writes `Shanyraq` = `"<path>\Shanyraq.Agent.exe"` and deletes a
leftover `SynypZhelisi` value (it accepts and ignores a legacy `student` argument).
