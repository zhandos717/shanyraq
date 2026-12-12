using System.IO;
using System.Drawing;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Shanyraq.Core;
using static Shanyraq.Student.Native;

namespace Shanyraq.Student;

/// <summary>Executes teacher "input" events with SendInput (mouse, wheel, virtual-key and Unicode character events).</summary>
internal static class InputInjector
{
    private static readonly HashSet<int> Extended = [0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2D, 0x2E, 0x5B, 0x5C, 0x6F, 0x90];
    private static readonly int InputSize = Marshal.SizeOf<INPUT>();

    public static int Run(JsonArray events)
    {
        int w = GetSystemMetrics(SM_CXSCREEN), h = GetSystemMetrics(SM_CYSCREEN);
        var n = 0;
        foreach (var node in events.Take(Wire.MaxInputEvents))
        {
            if (node is not JsonObject e) { n++; continue; }
            switch (Json.Str(e["t"]))
            {
                case "move":
                    Move(e, w, h);
                    break;
                case "down" or "up":
                    Move(e, w, h);
                    var down = Json.Str(e["t"]) == "down";
                    var flag = (e["b"] is null ? "l" : Json.Str(e["b"])) switch
                    {
                        "r" => down ? MOUSEEVENTF_RIGHTDOWN : MOUSEEVENTF_RIGHTUP,
                        "m" => down ? MOUSEEVENTF_MIDDLEDOWN : MOUSEEVENTF_MIDDLEUP,
                        _ => down ? MOUSEEVENTF_LEFTDOWN : MOUSEEVENTF_LEFTUP,
                    };
                    Mouse(flag, 0);
                    break;
                case "wheel":
                    Mouse(MOUSEEVENTF_WHEEL, unchecked((uint)Json.Int(e["d"], 0)));
                    break;
                case "vk":
                    var vk = Json.Int(e["k"], 0) & 255;
                    Key((ushort)vk, 0, (Json.Truthy(e["down"]) ? 0 : KEYEVENTF_KEYUP) | (Extended.Contains(vk) ? KEYEVENTF_EXTENDEDKEY : 0));
                    break;
                case "char":
                    var s = Json.Str(e["c"]);
                    if (s.Length > 0)
                    {
                        // first code point; surrogate pairs are sent as two UTF-16 units
                        var units = char.IsHighSurrogate(s[0]) && s.Length > 1 ? s[..2] : s[..1];
                        foreach (var u in units)
                        {
                            Key(0, u, KEYEVENTF_UNICODE);
                            Key(0, u, KEYEVENTF_UNICODE | KEYEVENTF_KEYUP);
                        }
                    }
                    break;
            }
            n++;
        }
        return n;
    }

    private static void Move(JsonObject e, int w, int h)
    {
        if (e["x"] is null) return;
        var x = Math.Clamp(Json.Double(e["x"], 0), 0, 1);
        var y = Math.Clamp(Json.Double(e["y"], 0), 0, 1);
        SetCursorPos((int)(x * (w - 1)), (int)(y * (h - 1)));
    }

    private static void Mouse(uint flags, uint data) =>
        SendInput(1, [new INPUT { type = INPUT_MOUSE, u = new InputUnion { mi = new MOUSEINPUT { dwFlags = flags, mouseData = data } } }], InputSize);

    private static void Key(ushort vk, ushort scan, uint flags) =>
        SendInput(1, [new INPUT { type = INPUT_KEYBOARD, u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = flags } } }], InputSize);
}
