using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

internal static class Program
{
    const string Version = "1.3.0";
    static void Count(string[] args, int min, int max)
    {
        if (args.Length < min || args.Length > max) throw new ArgumentException("Wrong argument count. See help.");
    }
    static int Number(string value, int min, int max)
    {
        int number;
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out number) || number < min || number > max)
            throw new ArgumentException("Expected an integer between " + min + " and " + max + ".");
        return number;
    }
    static int Coord(string value) { return Number(value, 0, 100000); }

    static object Run(string[] a)
    {
        string op = a.Length == 0 ? "help" : a[0].ToLowerInvariant();
        if (op == "help") return new { commands = new[] {
            "doctor", "windows", "inspect ID [limit=120]", "focus ID", "shot ID NEW.png", "preview ID [x y]", "end-hint",
            "check-row ID anchor label leftNeighbor", "mark-row ID anchor label leftNeighbor", "click-row ID anchor label leftNeighbor",
            "click ID x y [left|right|double]", "scroll ID x y steps", "drag ID x y endX endY",
            "key ID Ctrl+a", "type ID text", "type-file ID utf8-file" } };
        Desktop.Prepare();
        bool interactive = Desktop.IsInteractive();
        if (op == "doctor") {
            Count(a, 1, 1);
            return new { version = Version, interactiveDesktop = interactive, session = Process.GetCurrentProcess().SessionId };
        }
        if (!interactive) throw new ActionFault("DESKTOP_UNAVAILABLE", "Run the helper in the unlocked, interactive Windows desktop session.");
        if (op == "windows") { Count(a, 1, 1); return Desktop.List(); }
        if (op == "end-hint") { Count(a, 1, 1); VisualHint.Stop(); return new { action = op }; }
        Count(a, 2, 6);
        var window = Desktop.Resolve(a[1]);
        using (var hint = new VisualHint(window, op == "preview")) {
            switch (op) {
                case "click-row":
                    Count(a, 5, 5);
                    Desktop.ClickRow(window, a[2], a[3], a[4], hint);
                    break;
                case "check-row": case "mark-row":
                    Count(a, 5, 5);
                    return Desktop.MarkRow(window, a[2], a[3], a[4], hint, op == "mark-row");
                case "inspect":
                    Count(a, 2, 3);
                    var info = Desktop.Inspect(window, a.Length == 3 ? Number(a[2], 1, 2000) : 120);
                    hint.Show();
                    return info;
                case "focus":
                    Count(a, 2, 2);
                    Desktop.Focus(window);
                    hint.Show();
                    break;
                case "shot":
                    Count(a, 3, 3);
                    hint.BeforeCapture();
                    var shot = Desktop.Screenshot(window, a[2]);
                    hint.Show();
                    return shot;
                case "preview":
                    if (a.Length != 2 && a.Length != 4) throw new ArgumentException("Use preview ID [x y].");
                    Desktop.CheckFocus(window);
                    if (!hint.Preview(a.Length == 4 ? Desktop.Hit(window, Coord(a[2]), Coord(a[3])) : (System.Drawing.Point?)null))
                        throw new ApplicationException("The visual cue could not be displayed for this window.");
                    return new { action = op, target = a[1] };
                default:
                    Desktop.CheckFocus(window);
                    Input.IdleModifiers();
                    switch (op) {
                        case "click": Count(a, 4, 5); Input.Click(window, Coord(a[2]), Coord(a[3]), a.Length == 5 ? a[4] : "left", hint); break;
                        case "scroll": Count(a, 5, 5); Input.Scroll(window, Coord(a[2]), Coord(a[3]), Number(a[4], -100, 100), hint); break;
                        case "drag": Count(a, 6, 6); Input.Drag(window, Coord(a[2]), Coord(a[3]), Coord(a[4]), Coord(a[5]), hint); break;
                        case "key": Count(a, 3, 3); Input.Chord(window, a[2], hint); break;
                        case "type": Count(a, 3, 3); Input.Text(window, a[2], hint); break;
                        case "type-file":
                            Count(a, 3, 3);
                            Input.Text(window, File.ReadAllText(a[2], new UTF8Encoding(false, true)), hint);
                            break;
                        default: throw new ArgumentException("Unknown command. See help.");
                    }
                    break;
            }
            return new { action = op, target = a[1] };
        }
    }
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--visual-helper") return VisualHint.RunHelper();
        Console.OutputEncoding = new UTF8Encoding(false);
        var json = new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue };
        try {
            Console.WriteLine(json.Serialize(new { ok = true, result = Run(args), receipt = Input.Receipt.Report() }));
            return 0;
        }
        catch (Exception e) {
            Console.WriteLine(json.Serialize(new { ok = false, error = e.GetBaseException().Message, errorCode = ActionFault.Classify(e), receipt = Input.Receipt.Report() }));
            return 1;
        }
    }
}
