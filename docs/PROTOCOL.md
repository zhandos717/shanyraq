# Shanyraq (formerly «Сынып желісі») — wire protocol (v0.9)

This document describes the network protocol implemented by `Shanyraq.Core`
(wire version string `"0.9"`).

Two roles exist:

| Role    | Executable             | Listens on                  |
|---------|------------------------|-----------------------------|
| student | `Shanyraq.Agent.exe`   | UDP 50506 and TCP 50505     |
| teacher | `Shanyraq.Teacher.exe` | TCP 50507 (chat replies only, see §3a; any free port if taken) |

All JSON is UTF-8. Senders emit JSON with non-ASCII escaped as `\uXXXX`; spaces after the
`,` and `:` separators are accepted. Receivers must not depend on whitespace or on escaping.

## 1. Authentication (shared by UDP and TCP)

Every request carries the cabinet name and a signature:

```
ts  = int(unix_time_seconds)
sig = hex( HMAC-SHA256( key = utf8(password), msg = utf8(cab + "|" + str(ts)) ) )   # lowercase hex, 64 chars
```

`str(ts)` is the decimal text of the JSON number exactly as it appears (the teacher always sends an integer).

The student accepts a request when **all** hold:

1. `request.cab == config.cab` (exact, case-sensitive string compare),
2. `abs(now - ts) < 60` seconds (clocks of teacher and students must be within one minute),
3. `sig` equals the expected signature (constant-time compare).

Test vectors:

| pw          | cab         | ts         | sig |
|-------------|-------------|------------|-----|
| `secret`    | `214`       | 1700000000 | `36489f82883b85ab0ccdbf0788ed9d06a2d4854bcb352c6a8fbb27d1447f40f4` |
| `Құпия-сөз` | `Кабинет 7` | 1765280000 | `3287ebb5f997651129a2bd68f72ad9dab6ed4d22a99ce892cb155730ce6d0777` |

### Whole-request signature `sig2` (since v1.2.1, required)

`sig` alone covers only `cab|ts`, so a captured request could be resent with another command inside the
60-second window. Every request (discovery, TCP command, student chat) therefore also carries:

```
n    = random nonce, 24 hex chars
sig2 = hex( HMAC-SHA256( key = utf8(password), msg = utf8("v2\n" + canonical(request without "sig2")) ) )
```

`canonical` is JSON with object keys sorted by ordinal at every level, no whitespace, non-ASCII escaped as
`\uXXXX`, integral numbers written without a fraction. Receivers reject a request without a valid `sig2` and
remember each `n` for 120 s, so the same request is accepted only once. `sig` is still sent so v1.2.0 agents
keep working, but v1.2.1 agents no longer accept requests from older teachers: update all PCs together.

Files: a student refuses (`NO`) a file larger than 4 GB or one that would leave less than 1 GB free on the disk.

## 2. Discovery — UDP port 50506

Teacher → broadcast `255.255.255.255:50506` (socket with `SO_BROADCAST`), one datagram:

```json
{"t": "discover", "cab": "214", "ts": 1700000000, "sig": "<hex>"}
```

Teachers with chat (§3a) add two keys, which older students ignore (they are not part of the signature):
`"rp": 50507` (the teacher's chat port) and `"sc": true|false` (students may start a chat).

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
| `ip`  | string | student's primary IPv4 (the local address used to route to 10.255.255.255). Informational: the teacher keys students by the datagram's *source* address, not by this field |
| `mac` | string | MAC of the machine, lowercase hex, colon-separated; used for Wake-on-LAN |
| `pol` | bool   | `true` when the banned-app policy is on **and** the ban list is non-empty |
| `app` | string | title of the foreground window, stripped, max 80 chars (`""` if unknown) |
| `caps`| list   | optional features: `chat`, `nc` (see `screen` / `if`), `enc` (§3b), `upd` (accepts `update`, §3c). Absent in older agents; unknown entries must be ignored |
| `av`  | string | optional (since the update feature): the Shanyraq build, e.g. `"1.3.0"` (assembly version without `+commit`). Absent in older agents |
| `out` | int    | optional, present only when > 0: chat lines queued for the teacher (§3a) |
| `ver` | string | wire version. The teacher compares it with `"0.9"`: a mismatch shows "⚠ ескі нұсқа" and blocks remote control. Students report wire version `"0.9"` |

Invalid/unauthenticated datagrams are silently ignored. The teacher listens for replies for 1.5 s
and repeats the scan every 5 s; a student is "online" if it answered within the last 15 s.

The same signed `discover` is also sent **unicast** to UDP 50506 of every PC the teacher has seen
before (`known`) and of every address in the configured `scan_ranges` (CIDR `/16`–`/32`, `a.b.c.d-e`,
`a.b.c.d-a.b.c.e` or one IPv4; at most 4096 addresses in total), from the same socket, so classes behind
routers (other VLANs) are found too. Replies are deduplicated by source address.

## 2b. Teacher beacon — UDP port 50508 (optional)

Used only to pick a role on a new computer; never needed for teaching. Datagrams are **unsigned** JSON
and carry no secrets (the cabinet number is not secret: students broadcast it too).

* Every running teacher broadcasts every 2 s to `255.255.255.255:50508`:
  `{"t":"teacher","cab":"214","ver":"0.9","host":"<machine name>","id":"<random per process>"}`
* The role chooser and teachers listen on 50508 (`SO_REUSEADDR`). The chooser also broadcasts
  `{"t":"who"}` when it opens; a teacher answers that with its `teacher` packet unicast to the sender.
* If any teacher is heard, the chooser preselects «Student» and prefills its cabinet. A teacher that
  hears another `teacher` packet with the same `cab` (and a different `id`) shows a warning only.
* Agents and the student role never send or answer on 50508; student servers ignore these packets
  if they arrive on 50506.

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

* **ack** — the ASCII bytes `OK\n`. The teacher reads up to 8 bytes and checks `startswith(b"OK")`.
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
| `chat`     | `id` (string), `text` (string), optional `rp`, `sc` | — | blob: `{"ok": 1}` |
| `chatpull` | `ack` (string list of ids already stored), optional `rp`, `sc` | — | blob: `{"msgs": [{"id", "at", "from": "s", "text"}, ...]}` |
| `shutdown` | — | — | ack, then `shutdown /s /t 5` |
| `restart`  | — | — | ack, then `shutdown /r /t 5` |
| `lock`     | — | — | ack, then `LockWorkStation` |
| `update`   | `size` (int), `sha256` (64 hex), `ver` (string) | exactly `size` bytes of `Shanyraq.exe` | ack `OK\n` when verified, then the agent restarts; `NO\n` otherwise (§3c) |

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
* `if` (optional string, only sent to agents advertising `"nc"`): the tag of the JPEG the teacher
  already shows — FNV-1a 64 of the JPEG bytes, 16 lowercase hex digits. If the new capture encodes to
  the same tag, the agent replies with an **empty** blob (`size: 0`), and the teacher keeps its image.
  Agents without `nc` ignore the field, so it is safe to send but pointless.

Thumbnail sizes requested by the teacher depend on the card width: < 200 px → `w=320, q=50`;
< 300 px → `small: true`; otherwise `w=960, q=65`. Thumbnails are only fetched for cards on screen,
6–24 in parallel, each PC every `2 + max(0, online − 24) / 25` seconds (max 12).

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

#### `chat`, `chatpull`
Only sent to students whose `here` reply has `"chat"` in `caps`. See §3a.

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

## 3a. Chat (two-way, per PC)

Backward-compatible extension; agents advertise it with `"caps": ["chat"]`.

**Teacher → student.** TCP command `chat` (§3) with `id` (unique string, used for de-duplication) and
`text` (trimmed, at most 1000 characters). The student shows it in its chat window and answers `{"ok": 1}`.
Students without the capability get the one-way `msg` command instead, and the teacher's chat window
says that replies are not supported there.

**Student → teacher.** The teacher listens on TCP **50507** (or any free port when that is taken) and
advertises the port as `rp` in every `discover`, `chat` and `chatpull` request, together with `sc`
(students may start a chat; default on). The student remembers the request's *source address* + `rp`
and connects back with one header line, signed exactly like a teacher request (§1, same cabinet password):

```json
{"cab": "214", "ts": 1700000000, "sig": "<hex>", "cmd": "chat", "pc": 7, "id": "<id>", "text": "..."}
```

The teacher verifies cabinet/timestamp/signature, stores the line and only then replies `OK\n` (or `NO\n`).

Delivery is **at-least-once**. Every line stays in the student's outbox until the teacher has acknowledged
its id; the outbox holds at most 200 lines (oldest dropped) and is persisted next to the agent config
(`<config>.chat-outbox.jsonl`), so it survives an agent restart.

* push: the line is removed only after the teacher's `OK`; it is retried after the next `discover`;
* pull: while the outbox is non-empty the `here` reply carries `"out": n`. The teacher sends `chatpull`
  with `"ack": []`, stores what it receives, then sends `chatpull` again with `"ack": [ids]`. The student
  drops the acknowledged ids and always returns the remaining lines (`chatpull` never removes anything
  that was not acknowledged), so a lost reply or a lost ack only causes a repeat;
* the teacher drops lines whose `id` it already stored, so repeats are never shown twice.

Why this design: the push gives sub-second latency in the normal case; the pull through the existing
student port keeps working when the teacher's firewall blocks 50507 (only the student port must be
open, as before), with at most one scan interval (≈5 s) of delay. No new state is needed on
the teacher beyond the listener, and teachers or students that ignore the new keys behave as before.

The student's "Мұғалімге жазу" menu item is enabled only when a teacher with `rp` was heard within the
last 2 minutes and its latest `sc` was true. Replying in a chat the teacher started is always possible.

**History (teacher only).** `%APPDATA%\Shanyraq\chat\<cabinet>\pc-NN.jsonl`, one JSON object per line
(`{"id", "at": unix_ms, "from": "t"|"s", "text"}`); the last 200 lines per PC are kept (the file is
rewritten when it grows past 250). The student keeps no history on disk.

## 3b. Version 2: encrypted channel and teacher pinning

Since Shanyraq 2.0 every TCP connection on 50505 (teacher → student) and 50507 (student → teacher chat push) is
wrapped in an encrypted channel, and students accept commands only from teacher keys they have pinned. UDP
discovery (50506) and the beacon (50508) are unchanged. `ver` in `here` stays `"0.9"` (the teacher's
remote-control gate compares it); a v2 agent is recognised by the capability **`enc`** in `caps`.

### Handshake (plaintext lines, then records)

1. Client → server: `{"v":2,"epk":"<base64 SubjectPublicKeyInfo of an ephemeral P-256 ECDH key>"}\n`
2. Server → client: `{"v":2,"epk":"..."}\n` (its own ephemeral key). The client sends nothing else before this line.
3. Both: `secret = ECDH(own ephemeral private, peer ephemeral public)` (raw X coordinate, 32 bytes),
   `salt = SHA256(ascii(clientEpkB64) || ascii(serverEpkB64))`,
   `k_c2s = HKDF-SHA256(secret, salt, info="shanyraq2 c2s", 32)`, `k_s2c = HKDF-SHA256(secret, salt, info="shanyraq2 s2c", 32)`.
4. **Teacher proof**: the side that is the teacher (client on 50505, server on 50507) sends, as its first record,
   `{"tpk":"<base64 SPKI of the teacher's long-term ECDsa P-256 key>","tsig":"<base64 signature>","name":"<teacher PC name>"}`
   where `tsig` = ECDsa P-256/SHA-256, IEEE P1363 (r‖s, 64 bytes) over
   `UTF8("shanyraq2-teacher|" + clientEpkB64 + "|" + serverEpkB64)`. The student side reads this record before
   anything else and closes the connection if the key is not P-256 or the signature does not verify.

Fingerprint of a teacher key = first 16 hex characters (upper case) of `SHA256(SPKI)`, shown grouped by four:
`AB12 CD34 EF56 7890`. The teacher shows its own in Settings → System; students see it in their settings.

### Records

Each record: 4-byte big-endian ciphertext length `n` (0 ≤ n ≤ 1 MiB) ‖ ciphertext (n bytes) ‖ 16-byte GCM tag.
AES-256-GCM with the key of the direction, nonce = 4 zero bytes ‖ 64-bit big-endian record counter of that
direction (starting at 0, the proof record included), associated data = the 4 length bytes. Writers split data into
records of at most 64 KiB. A bad tag, an oversize length, a truncated record or counter exhaustion closes the
connection (IOException). End of stream at a record boundary is a normal end.

After the handshake the protocol of sections 3 and 3a runs unchanged inside the channel (header line, `OK <n>`
blobs, raw file bytes, chat header). Every header is still sealed with `sig2` (section 1) — that is the password check.

### Student rules (50505)

* A first line that is not a v2 hello is dropped: the connection is closed without an answer (v1 teachers cannot
  control v2 agents).
* After a valid proof the header is checked (`sig2`, replay guard). Wrong password → `NO\n`.
* Pinning (student config, `"student"` object next to `cab`/`pc`/`pw`):
  `"teachers": [{"pk","fp","name","added"}]`, `"pending": {"pk","fp","name","seen"}` (times in Unix seconds).
  * No teacher pinned yet: the first teacher whose proof verifies **and** whose header passes the password check is
    pinned (trust on first use) and the command runs.
  * Pinned key: the command runs.
  * Unknown key with a valid password: the student replies `NO pin\n`, stores it as the single pending teacher
    (replacing an older pending one) and shows a tray notice. The pending teacher is allowed (or pinned teachers
    removed) in the password-protected student settings.
* `NO pin\n` starts with `NO`, so older code reads it as a plain refusal; a v2 teacher shows
  "waiting for approval on the student PC".

### Teacher rules

* The teacher's long-term key is created on first use and stored as PKCS#8 in
  `%LOCALAPPDATA%\Shanyraq\teacher.key`, DPAPI-protected (CurrentUser).
* Commands use the channel for every PC unless its latest `here` lacked `enc` (v1.x agent): those stay plaintext as
  before, so a v2 teacher still controls old agents.

### Chat push (50507)

* v2 students connect with the channel, the teacher being the server and sending the proof. The student sends the
  chat header only if the proven key is in its pinned list; otherwise (including "nothing pinned yet") the line stays
  in the outbox and can still be fetched by `chatpull`.
* The teacher's listener detects the version by the first line: a v2 hello starts the channel; anything else is
  handled as the v1 plaintext header.

## 3c. Updates

### Student update over the LAN (`update`)

Agents that can update themselves advertise `upd` in `caps` (only v2 agents, together with `enc`) and report their
build as `av`. The teacher marks online PCs whose `av` is older than its own build and, on "Update students", sends its
**own running exe** to the targeted ones (8 at a time):

```json
{"cab": "214", "ts": 1700000000, "sig": "...", "sig2": "...", "n": "...", "cmd": "update", "size": 73400320, "sha256": "<64 hex>", "ver": "1.3.0"}
```

followed by exactly `size` bytes. The student replies `NO\n` (and keeps running the old build) unless **all** hold:

* the request came over the encrypted channel (§3b) — never in plaintext;
* the teacher key was already pinned **before** this request (trust on first use still pins the key, but that
  first request is not allowed to be an `update`); an unknown key gets `NO pin` as usual;
* `0 < size ≤ 300 MB` and at least 1 GB stays free on the exe's disk afterwards;
* `ver` is strictly newer than the agent's own build (semver-style numeric compare; same or older is refused);
* the received bytes start with `MZ` and their SHA-256 equals `sha256`.

The bytes are written to a temp file next to the agent's exe (same volume). After `OK\n` the agent exits its loop,
renames the running `Shanyraq.exe` to `Shanyraq.exe.old`, moves the new file into place and starts it with its
original command-line arguments (`--no-autostart` etc. are kept); if any step fails the rename is rolled back and the
old build is started again. Every start deletes a leftover `Shanyraq.exe.old`. The teacher waits up to 60 s for the
reply after the last byte; refusals that happen before the payload close the connection, which the teacher also counts
as a failure.

### Teacher update from GitHub

Not part of the wire protocol. On start (at most once per 24 h; the time of the last successful check is kept in the
config as `update_checked`, Unix seconds) the teacher requests
`https://api.github.com/repos/zhandos717/shanyraq/releases/latest` (User-Agent `Shanyraq`, 10 s timeout). Any failure
means "no update". If `tag_name` (without `v`) is newer than its build, the teacher shows a notice with an "Update"
button, downloads the asset `Shanyraq.exe` next to its exe, checks size (> 10 MB, equal to the asset size), `MZ` and —
when the asset has a `digest` (`sha256:<hex>`) — the SHA-256, then swaps the exe as above and restarts as `teacher`.

## 4. Configuration file

Not part of the wire protocol. Shanyraq uses
`%USERPROFILE%\.shanyraq.json`; if it does not exist, the previous config file `%USERPROFILE%\.synyp_zhelisi.json`
is read once as a migration source (it is never modified). One file is shared by both roles on a machine:

```json
{
  "student":  {"cab": "214", "pc": 7, "pw": "secret"},
  "policy":   {"on": true, "ban": ["steam", "discord"]},
  "teacher":  {"cab": "214", "pw": "secret"},
  "known":    {"192.168.1.27": {"pc": 7, "mac": "22:e1:5d:ab:37:ff"}},
  "role":     "teacher",
  "scan_ranges": ["10.0.6.0/24", "10.0.7.10-90"],
  "cabinets": [
    {"cab": "214", "pw": "secret",
     "sections": [{"name": "1-топ", "color": "#0078D4", "pcs": [1, 2, 3]}],
     "known": {"192.168.1.27": {"pc": 7, "mac": "22:e1:5d:ab:37:ff"}}}
  ],
  "blocklist": ["steam", "discord"],
  "enforce":  true,
  "chat_students": true
}
```

`role` (`teacher` / `student`) is what `Shanyraq.exe` without arguments starts. `cabinets` holds every
cabinet a teacher manages; `teacher` and top-level `known` mirror the current one so older versions keep
working. A config without `cabinets` is migrated from `teacher` + `known`. Sections are teacher-side
only and never sent on the wire.

Earlier versions also stored license keys/stamps (`license`, `st_t0`, `st_t1`); these are
ignored, and unknown keys are preserved when the file is rewritten.

## 5. Autostart

`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`. The student role writes `Shanyraq` =
`"<path>\Shanyraq.exe" student --tray`; the teacher's "start with Windows" writes the same value with
`teacher --tray`. Both delete leftovers of earlier versions: `SynypZhelisi` and `Shanyraq.Teacher`.

Roles of `Shanyraq.exe`: `teacher`, `student`, or none (saved `role`, else the chooser). Student-only
flags (`--no-autostart`, `--quiet`, `--tcp-port`, …) imply the student role, so command lines of the
old `Shanyraq.Agent.exe` keep working.
