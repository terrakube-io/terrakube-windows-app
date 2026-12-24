using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using Drawing = System.Drawing;

namespace Terrakube;

internal sealed class Settings
{
    static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TerrakubeWatch");
    static readonly string FileName = Path.Combine(Folder, "settings.json");
    public string Endpoint { get; set; } = "";
    public string Web { get; set; } = "";
    public List<Project> Watch { get; set; } = [];
    public int Interval { get; set; } = 60;
    public bool Dark { get; set; }
    public bool Live { get; set; }
    public bool Notify { get; set; }
    public static Settings Load()
    {
        if (!File.Exists(FileName)) return new();
        var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FileName)) ?? throw new Problem("Invalid settings file.");
        if (s.Endpoint.Length > 0) { s.Endpoint = Api.Endpoint(s.Endpoint); s.Web = Api.Web(s.Endpoint, s.Web); }
        if (s.Interval is not (0 or 15 or 30 or 60 or 300 or 900)) s.Interval = 60;
        return s;
    }
    public void Save()
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(FileName + ".tmp", JsonSerializer.Serialize(this));
        File.Move(FileName + ".tmp", FileName, true);
    }
}

internal static class Startup
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name = "TerrakubeWatch";
    public static bool Enabled => Registry.GetValue(@"HKEY_CURRENT_USER\" + Key, Name, null) is string;
    public static void Set(bool on)
    {
        using var key = Registry.CurrentUser.CreateSubKey(Key);
        if (on) key.SetValue(Name, "\"" + Environment.ProcessPath + "\" --background");
        else key.DeleteValue(Name, false);
    }
}

// Generic credentials are scoped to the endpoint and the current Windows logon session.
internal static class Vault
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Credential
    {
        public uint Flags, Type;
        public string Target;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME Written;
        public uint Size;
        public IntPtr Blob;
        public uint Persist, Count;
        public IntPtr Attributes;
        public string? Alias, User;
    }
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredWriteW(ref Credential item, uint flags);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredReadW(string target, uint type, uint flags, out IntPtr result);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredDeleteW(string target, uint type, uint flags);
    [DllImport("advapi32.dll")] static extern void CredFree(IntPtr item);
    static string Target(string endpoint) => "TerrakubeWatch:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(endpoint)));
    public static void Store(string endpoint, Session session)
    {
        var bytes = Encoding.UTF8.GetBytes(session.Expires.ToUnixTimeSeconds() + "\n" + session.Token);
        var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            var c = new Credential { Type = 1, Persist = 1, Target = Target(endpoint), User = "Terrakube Watch", Blob = pin.AddrOfPinnedObject(), Size = (uint)bytes.Length };
            if (!CredWriteW(ref c, 0)) throw new Problem("Windows Credential Manager could not save this session. Sign-in was not retained.");
        }
        finally { CryptographicOperations.ZeroMemory(bytes); pin.Free(); }
    }
    public static Session? Load(string endpoint)
    {
        if (!CredReadW(Target(endpoint), 1, 0, out var ptr))
        {
            if (Marshal.GetLastWin32Error() == 1168) return null;
            throw new Problem("Cannot read Windows Credential Manager.");
        }
        try
        {
            var c = Marshal.PtrToStructure<Credential>(ptr);
            var data = Marshal.PtrToStringUTF8(c.Blob, (int)c.Size)!.Split('\n', 2);
            return new(data[1], DateTimeOffset.FromUnixTimeSeconds(long.Parse(data[0])));
        }
        finally { CredFree(ptr); }
    }
    public static void Clear(string endpoint)
    {
        if (!CredDeleteW(Target(endpoint), 1, 0) && Marshal.GetLastWin32Error() != 1168)
            throw new Problem("Could not remove the session. Remove TerrakubeWatch in Credential Manager.");
    }
}

internal static class TrayArt
{
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr handle);
    public static Drawing.Icon Make(int count)
    {
        using var bitmap = new Drawing.Bitmap(64, 64);
        using var g = Drawing.Graphics.FromImage(bitmap);
        g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
        void Face(string color, params Drawing.Point[] points)
        {
            using var brush = new Drawing.SolidBrush(Drawing.ColorTranslator.FromHtml(color));
            g.FillPolygon(brush, points);
        }
        Face("#d9c7e9", new(4, 46), new(4, 18), new(30, 3), new(30, 32));
        Face("#b694d7", new(30, 3), new(56, 18), new(56, 46), new(30, 32));
        Face("#7a47b7", new(4, 46), new(30, 32), new(56, 46), new(30, 61));
        if (count > 0)
        {
            g.FillEllipse(Drawing.Brushes.Crimson, 28, 0, 36, 36);
            using var font = new Drawing.Font("Segoe UI", 25, Drawing.FontStyle.Bold, Drawing.GraphicsUnit.Pixel);
            using var format = new Drawing.StringFormat { Alignment = Drawing.StringAlignment.Center, LineAlignment = Drawing.StringAlignment.Center };
            g.DrawString(count > 9 ? "+" : count.ToString(), font, Drawing.Brushes.White, new Drawing.RectangleF(28, 0, 36, 35), format);
        }
        var h = bitmap.GetHicon();
        try { return (Drawing.Icon)Drawing.Icon.FromHandle(h).Clone(); } finally { DestroyIcon(h); }
    }
}
