using System.Text;
using System.Text.Json;
using System.Collections.Generic;
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace FlowDesk;
public sealed class App : Application
{
    [STAThread] public static void Main() => new App().Run(new Desk());
}
public sealed partial class Desk : Window
{
    static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FlowProxy", "FlowDesk");
    static readonly string Last = Path.Combine(Root,"connection.json");
    sealed record Profile(string Host,string Port,string Proxy,string ProxyPort,bool Socks,bool Slow);
    Process? client;
    bool closing, loading;
    static string AccountFile(string dest) => Path.Combine(Root,"accounts",Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(dest.ToLowerInvariant())))+".bin");
    static void AtomicWrite(string file, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!); string tmp = file+Guid.NewGuid().ToString("N");
        try { File.WriteAllBytes(tmp,bytes); File.Move(tmp,file,true); } finally { File.Delete(tmp); }
    }
    void SaveAccount(string dest,string name,string password)
    {
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(new[]{dest,name,password});
        try { AtomicWrite(AccountFile(dest),ProtectedData.Protect(plain,null,DataProtectionScope.CurrentUser)); }
        finally { CryptographicOperations.ZeroMemory(plain); }
        forget.Visibility = Visibility.Visible;
    }
    void RestoreAccount()
    {
        loading = true;
        try {
            secret.Clear(); user.Clear(); remember.IsChecked = false; forget.Visibility = Visibility.Collapsed;
            string dest = Endpoint(server.Text,port.Text), file = AccountFile(dest); if (!File.Exists(file)) return;
            forget.Visibility = Visibility.Visible; var plain = ProtectedData.Unprotect(File.ReadAllBytes(file),null,DataProtectionScope.CurrentUser);
            try { var parts = JsonSerializer.Deserialize<string[]>(plain); if (parts is not { Length:3 } || !string.Equals(parts[0],dest,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
                user.Text = parts[1]; secret.Password = parts[2]; remember.IsChecked = true;
            } finally { CryptographicOperations.ZeroMemory(plain); }
        } catch(FormatException) { } catch(Exception) { status.Text = "حساب ذخیره‌شده خوانده نشد؛ دوباره وارد کن یا حساب قبلی را حذف کن."; }
        finally { loading = false; }
    }
    void ForgetAccount()
    {
        if (loading || forget.Visibility != Visibility.Visible) return;
        try { File.Delete(AccountFile(Endpoint(server.Text,port.Text))); RestoreAccount(); status.Text = "حساب این سرور از دستگاه حذف شد."; }
        catch(Exception) { status.Text = "حذف حساب انجام نشد؛ دسترسی پوشه را بررسی کن."; }
    }
    public Desk()
    {
        InitializeComponent(); Theme(); SystemEvents.UserPreferenceChanged += ThemeChanged;
        try { if (File.Exists(Last) && JsonSerializer.Deserialize<Profile>(File.ReadAllBytes(Last)) is {} p) {
            server.Text=p.Host; port.Text=p.Port; proxy.Text=p.Proxy; proxyPort.Text=p.ProxyPort; socks.IsChecked=p.Socks; slow.IsChecked=p.Slow;
        }} catch(Exception) { status.Text = "تنظیمات قبلی خوانده نشد؛ سرور را وارد کن."; }
        RestoreAccount(); server.TextChanged += (_,_) => RestoreAccount(); port.TextChanged += (_,_) => RestoreAccount();
        forget.Click += (_,_) => ForgetAccount(); remember.Unchecked += (_,_) => ForgetAccount(); start.Click += async (_,_) => await RunSession();
        Closed += (_,_) => { closing = true; SystemEvents.UserPreferenceChanged -= ThemeChanged; try { if (client is { HasExited:false }) client.Kill(true); } catch (InvalidOperationException) {} };
    }
    void ThemeChanged(object sender, UserPreferenceChangedEventArgs e) => Dispatcher.InvokeAsync(Theme);
    void Theme()
    {
        bool dark = Equals(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme",1),0);
        void Set(string key,string light,string night) => Resources[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? night : light));
        Set("Ink","#172D40","#E8F1F4"); Set("Muted","#475E6F","#BACCD2"); Set("Edge","#CBD8DF","#435764"); Set("Page","#EEF3F6","#13232E"); Set("Surface","#FFFFFF","#203340");
    }
    static string Endpoint(string raw, string number)
    {
        string h = raw.Trim(); if (h.StartsWith('[') && h.EndsWith(']')) h = h[1..^1];
        if (IPAddress.TryParse(h,out var ip)) h = ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? $"[{ip}]" : ip.ToString();
        else if (Uri.CheckHostName(h) != UriHostNameType.Dns || h.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '.'))) throw new FormatException("نام میزبان یا IP معتبر وارد کن؛ آدرس نباید شامل پروتکل یا پورت باشد.");
        if (!int.TryParse(number.Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out int p) || p is <1 or >65535) throw new FormatException("پورت باید عدد انگلیسی بین ۱ تا ۶۵۵۳۵ باشد."); return $"{h}:{p}";
    }
    static string Engine()
    {
        Directory.CreateDirectory(Root); using var data = Assembly.GetExecutingAssembly().GetManifestResourceStream("engine") ?? throw new IOException("Missing engine resource");
        string dir = Path.Combine(Root, Convert.ToHexString(SHA256.HashData(data))), exe = Path.Combine(dir,"sdl-freerdp.exe"); if (File.Exists(exe)) return exe;
        data.Position = 0; string tmp = Path.Combine(Root,Guid.NewGuid().ToString("N")); Directory.CreateDirectory(tmp);
        try { ZipFile.ExtractToDirectory(data,tmp); if (!File.Exists(Path.Combine(tmp,"sdl-freerdp.exe"))) throw new IOException("Incomplete engine"); try { Directory.Move(tmp,dir); } catch(IOException) when(File.Exists(exe)) {} }
        finally { if(Directory.Exists(tmp)) Directory.Delete(tmp,true); } return exe;
    }
    async Task RunSession()
    {
        if (!start.IsEnabled) return; start.IsEnabled = false;
        try {
            string dest = Endpoint(server.Text,port.Text); string? via = socks.IsChecked == true ? Endpoint(proxy.Text,proxyPort.Text) : null; bool lite = slow.IsChecked == true;
            string name = user.Text.Trim(), password = secret.Password;
            if (name.Any(char.IsControl) || password.Any(char.IsControl)) throw new FormatException("نام کاربری یا رمز نباید نویسهٔ کنترلی داشته باشد.");
            if ((name.Length==0 && password.Length>0) || (remember.IsChecked==true && (name.Length==0 || password.Length==0))) throw new FormatException("برای ذخیرهٔ حساب، نام کاربری و رمز را کامل وارد کن.");
            panel.IsEnabled = false; status.Text = "آماده‌سازی موتور اتصال…"; string exe = await Task.Run(Engine); if (closing) return;
            AtomicWrite(Last,JsonSerializer.SerializeToUtf8Bytes(new Profile(server.Text,port.Text,proxy.Text,proxyPort.Text,socks.IsChecked==true,lite)));
            if (remember.IsChecked==true) SaveAccount(dest,name,password);
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Root, RedirectStandardInput = true, StandardInputEncoding = new UTF8Encoding(false) };
            foreach(string key in psi.Environment.Keys.Where(k => k.EndsWith("_proxy",StringComparison.OrdinalIgnoreCase)).ToArray()) psi.Environment.Remove(key);
            foreach(string key in new[]{"APPDATA","LOCALAPPDATA","HOME","XDG_CONFIG_HOME","XDG_CACHE_HOME"}) psi.Environment[key] = Root;
            psi.ArgumentList.Add("/args-from:stdin");
            List<string> lines = ["/v:"+dest,"/f","/sec:nla","+auto-reconnect","/auto-reconnect-max-retries:12","/title:FlowDesk - "+dest];
            if (via != null) lines.AddRange(["/proxy:socks5://"+via,"-multitransport"]);
            //DEFAULT: Use native fullscreen even on slow links. Reduce nonessential traffic instead of shrinking the window.
            if (lite) lines.AddRange(["/network:modem","/bpp:16","/audio-mode:2","-clipboard","-fonts","-themes","-wallpaper","-window-drag","-menu-anims","+compression","/compression-level:2","/timeout:45000"]);
            else lines.AddRange(["/network:auto","+clipboard"]);
            if (name.Length>0) lines.Add("/u:"+name);
            if (password.Length>0) lines.Add("/p:"+password);
            using var proc = Process.Start(psi) ?? throw new IOException(); client = proc;
            try {
                using (var writer = proc.StandardInput) { writer.NewLine="\n"; foreach(var arg in lines) await writer.WriteLineAsync(arg); }
                lines.Clear(); password=string.Empty;
                status.Text = via==null ? $"جلسهٔ تمام‌صفحه • مستقیم به {dest}" : $"جلسهٔ تمام‌صفحه • از {via} به {dest}";
                await proc.WaitForExitAsync(); status.Text = proc.ExitCode is 0 or 1 ? "پنجرهٔ جلسه بسته شد." : $"جلسه پایان یافت (کد {proc.ExitCode}). مسیر شبکه و اطلاعات ورود را بررسی کن.";
            } finally { if (!proc.HasExited) proc.Kill(true); client=null; }
        } catch(FormatException e) { status.Text = e.Message; } catch(Exception) { status.Text = "اجرای جلسه انجام نشد؛ دسترسی فایل‌های برنامه و تنظیمات اتصال را بررسی کن."; }
        finally { client = null; panel.IsEnabled = true; start.IsEnabled = true; }
    }
}
