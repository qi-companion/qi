using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

// 极简网页服务：自己写，不用系统那个要管理员权限的组件。
// 第 4 步：真正的聊天——网页和桌面共用同一份记忆、同一个她。
// 数据：auth.txt 存密码；web.html 是页面；通行证只在内存里，程序关了要重登。
public static class Web
{
    static TcpListener _listener;
    static string _dir = "";
    static string _pageCache = "";
    public static int Port = 8000;
    public static string LastError = "";
    public static bool Running = false;
    static string _password = "";
    public static string Password { get { return _password; } }
    static string _localIp = "";
    public static string Address
    {
        get
        {
            if (_localIp == "") _localIp = FindLocalIp();
            return "http://" + _localIp + ":" + Port;
        }
    }

    // 找本机在局域网里的地址（优先 192.168 段的家用网段）
    static string FindLocalIp()
    {
        try
        {
            var list = new List<string>();
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    string ip = ua.Address.ToString();
                    if (ip.StartsWith("169.254")) continue;
                    list.Add(ip);
                }
            }
            foreach (string ip in list) if (ip.StartsWith("192.168.")) return ip;
            foreach (string ip in list) if (ip.StartsWith("10.")) return ip;
            foreach (string ip in list) if (ip.StartsWith("172.")) return ip;
            if (list.Count > 0) return list[0];
        }
        catch { }
        return "127.0.0.1";
    }

    // 由 Program 在启动后塞进来：一句话的完整处理
    public static Func<string, Action<string>, Action<string, string>, Action<string>, Task> TurnHandler;
    // 由 Program 塞进来：取她的名字（网页标题用）
    public static Func<string> NameProvider;
    // 由 Program 塞进来：现在能不能聊（有没有设定好人设）
    public static Func<bool> ReadyCheck;

    static readonly Dictionary<string, DateTime> _sessions = new Dictionary<string, DateTime>();
    static readonly Dictionary<string, int> _failCount = new Dictionary<string, int>();
    static readonly Dictionary<string, DateTime> _lockUntil = new Dictionary<string, DateTime>();
    static readonly object _lock = new object();

    public static void Start(int port, string dir)
    {
        Port = port;
        _dir = dir;
        LoadPassword(Path.Combine(dir, "auth.txt"));
        LoadPage(Path.Combine(dir, "web.html"));
        try
        {
            // 监听所有网卡：家里 wifi 里的设备都能连
            _listener = new TcpListener(IPAddress.Any, port);
            _listener.Start();
            Running = true;
            var t = new Thread(AcceptLoop);
            t.IsBackground = true;
            t.Name = "web-accept";
            t.Start();
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            Running = false;
        }
    }

    static void LoadPage(string file)
    {
        try
        {
            if (File.Exists(file)) _pageCache = File.ReadAllText(file, Encoding.UTF8);
        }
        catch { }
        if (string.IsNullOrEmpty(_pageCache))
            _pageCache = "<!DOCTYPE html><html><head><meta charset='utf-8'><title>她</title></head>"
                       + "<body style='background:#14161a;color:#ededed;font-family:sans-serif'>"
                       + "<h2>页面文件 web.html 没找到</h2><p>把它放回程序目录再重启。</p></body></html>";
    }

    // ---------- 密码 ----------

    static void LoadPassword(string file)
    {
        try
        {
            if (File.Exists(file))
            {
                string s = File.ReadAllText(file, Encoding.UTF8).Trim();
                if (s.Length >= 6) { _password = s; return; }
            }
            _password = MakePassword(16);
            File.WriteAllText(file, _password, new UTF8Encoding(false));
        }
        catch { _password = "tmp" + Guid.NewGuid().ToString("N").Substring(0, 10); }
    }

    static string MakePassword(int len)
    {
        const string chars = "abcdefghjkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        var bytes = new byte[len];
        using (var rng = new RNGCryptoServiceProvider()) rng.GetBytes(bytes);
        var sb = new StringBuilder();
        for (int i = 0; i < len; i++) sb.Append(chars[bytes[i] % chars.Length]);
        return sb.ToString();
    }

    // ---------- 通行证 ----------

    static string NewSession()
    {
        string token = Guid.NewGuid().ToString("N");
        lock (_lock) { CleanSessions(); _sessions[token] = DateTime.Now.AddDays(7); }
        return token;
    }

    static bool ValidSession(string token)
    {
        if (string.IsNullOrEmpty(token)) return false;
        lock (_lock)
        {
            DateTime exp;
            if (!_sessions.TryGetValue(token, out exp)) return false;
            if (exp < DateTime.Now) { _sessions.Remove(token); return false; }
            return true;
        }
    }

    static void CleanSessions()
    {
        var dead = new List<string>();
        foreach (var kv in _sessions) if (kv.Value < DateTime.Now) dead.Add(kv.Key);
        foreach (string k in dead) _sessions.Remove(k);
    }

    // ---------- 防猜 ----------

    static bool IsLocked(string ip)
    {
        lock (_lock)
        {
            DateTime until;
            if (!_lockUntil.TryGetValue(ip, out until)) return false;
            if (until <= DateTime.Now) { _lockUntil.Remove(ip); _failCount.Remove(ip); return false; }
            return true;
        }
    }

    static void RecordFail(string ip)
    {
        lock (_lock)
        {
            int n;
            if (!_failCount.TryGetValue(ip, out n)) n = 0;
            n++;
            _failCount[ip] = n;
            if (n >= 5) _lockUntil[ip] = DateTime.Now.AddMinutes(10);
        }
    }

    static void ClearFail(string ip)
    {
        lock (_lock) { _failCount.Remove(ip); _lockUntil.Remove(ip); }
    }

    // ---------- 网络 ----------

    static void AcceptLoop()
    {
        while (true)
        {
            TcpClient c = null;
            try { c = _listener.AcceptTcpClient(); }
            catch { Thread.Sleep(50); continue; }
            var t = new Thread(delegate () { Handle(c); });
            t.IsBackground = true;
            t.Start();
        }
    }

    static async void Handle(TcpClient c)
    {
        try
        {
            using (c)
            using (var ns = c.GetStream())
            {
                c.NoDelay = true;
                c.ReceiveTimeout = 8000;
                c.SendTimeout = 120000;
                string head = ReadHead(ns);
                if (head == null) return;
                string[] lines = head.Split(new string[] { "\r\n" }, StringSplitOptions.None);
                string[] p = lines[0].Split(' ');
                string method = p.Length > 0 ? p[0] : "GET";
                string path = p.Length > 1 ? p[1] : "/";

                var headers = new Dictionary<string, string>();
                for (int i = 1; i < lines.Length; i++)
                {
                    int idx = lines[i].IndexOf(':');
                    if (idx > 0) headers[lines[i].Substring(0, idx).Trim().ToLowerInvariant()] = lines[i].Substring(idx + 1).Trim();
                }
                int clen = 0;
                string cls;
                if (headers.TryGetValue("content-length", out cls)) int.TryParse(cls, out clen);
                string bodyText = Encoding.UTF8.GetString(ReadBody(ns, clen));
                string sid = GetCookie(headers.ContainsKey("cookie") ? headers["cookie"] : "", "sid");
                string ip = ((IPEndPoint)c.Client.RemoteEndPoint).Address.ToString();
                string route = path;
                int q = route.IndexOf('?');
                if (q >= 0) route = route.Substring(0, q);

                if (method == "GET" && route == "/health") { SendText(ns, 200, "ok"); return; }

                if (method == "POST" && route == "/login")
                {
                    if (IsLocked(ip)) { SendText(ns, 200, LoginPage("试太多次了，等十分钟再来", true)); return; }
                    if (FormValue(bodyText, "pw") == _password)
                    {
                        ClearFail(ip);
                        SendRedirect(ns, "/", "sid=" + NewSession() + "; HttpOnly; Path=/; Max-Age=604800");
                        return;
                    }
                    RecordFail(ip);
                    SendText(ns, 200, LoginPage("密码不对，再想想", false));
                    return;
                }

                if (method == "POST" && route == "/logout")
                {
                    lock (_lock) { _sessions.Remove(sid); }
                    SendText(ns, 200, LoginPage("", false));
                    return;
                }

                if (method == "GET" && route == "/")
                {
                    if (!ValidSession(sid)) { SendText(ns, 200, LoginPage("", IsLocked(ip))); return; }
                    // 还没设定好人（比如刚清空记忆）：整个站点当不存在
                    if (ReadyCheck != null && !ReadyCheck()) { SendText(ns, 404, NotFoundPage()); return; }
                    SendText(ns, 200, _pageCache);
                    return;
                }

                if (method == "GET" && route == "/history")
                {
                    if (!ValidSession(sid)) { SendText(ns, 401, "no"); return; }
                    if (ReadyCheck != null && !ReadyCheck()) { SendText(ns, 404, NotFoundPage()); return; }
                    SendText(ns, 200, HistoryJson(40, QueryLong(path, "after")));
                    return;
                }

                if (method == "POST" && route == "/chat")
                {
                    if (!ValidSession(sid)) { SendText(ns, 401, "no"); return; }
                    if (ReadyCheck != null && !ReadyCheck()) { SendText(ns, 404, NotFoundPage()); return; }
                    if (TurnHandler == null) { SendText(ns, 503, "服务还没准备好"); return; }
                    string msg = JsonString(bodyText, "msg");
                    if (msg.Trim() == "") { SendText(ns, 400, "空的"); return; }
                    await ChatStream(ns, msg);
                    return;
                }

                SendText(ns, 404, "没有这个页面");
            }
        }
        catch { }
    }

    // 流式返回她的话：事件流（每片字一个 data: 包）
    static async Task ChatStream(NetworkStream ns, string msg)
    {
        // 先记下动手前文件有多少行：这一轮我们自己会写 2 行，
        // 所以收尾时告诉网页"序号到 before+2"，它就不会把自己的话再显示一遍。
        long before = 0;
        try
        {
            string mf0 = Path.Combine(_dir, "memory.jsonl");
            if (File.Exists(mf0)) before = File.ReadAllLines(mf0, Encoding.UTF8).Length;
        }
        catch { }

        WriteChunkedHead(ns);
        // 先把"她在忙"告诉页面，免得排队时用户以为消息丢了
        try { if (Program.IsBusy) WriteChunk(ns, "data: {\"wait\":true}\n\n"); } catch { }
        bool dead = false;
        var ser = new JavaScriptSerializer();
        try
        {
            await TurnHandler(msg,
                delegate (string t)
                {
                    if (dead) return;
                    try
                    {
                        WriteChunk(ns, "data: " + ser.Serialize(new Dictionary<string, object> { { "t", t } }) + "\n\n");
                    }
                    catch { dead = true; }
                },
                delegate (string finalText, string rawText)
                {
                    if (dead) return;
                    try
                    {
                        WriteChunk(ns, "data: " + ser.Serialize(new Dictionary<string, object> { { "final", finalText } }) + "\n\n");
                    }
                    catch { dead = true; }
                },
                delegate (string err)
                {
                    if (dead) return;
                    try
                    {
                        WriteChunk(ns, "data: " + ser.Serialize(new Dictionary<string, object> { { "err", err } }) + "\n\n");
                    }
                    catch { dead = true; }
                });
        }
        catch (Exception ex)
        {
            try { WriteChunk(ns, "data: " + ser.Serialize(new Dictionary<string, object> { { "err", ex.Message } }) + "\n\n"); } catch { dead = true; }
        }
        // 收尾时读实际写到第几条：这一轮一定排着队写的，不会有别人插进来
        long doneSeq = before;
        try
        {
            string mf1 = Path.Combine(_dir, "memory.jsonl");
            if (File.Exists(mf1)) doneSeq = File.ReadAllLines(mf1, Encoding.UTF8).Length;
        }
        catch { }
        try { WriteChunk(ns, "data: {\"done\":true,\"seq\":" + doneSeq + "}\n\n"); EndChunked(ns); } catch { }
    }

    static string ReadHead(NetworkStream ns)
    {
        var sb = new StringBuilder();
        int b;
        while ((b = ns.ReadByte()) != -1)
        {
            sb.Append((char)b);
            int n = sb.Length;
            if (n >= 4 && sb[n - 4] == '\r' && sb[n - 3] == '\n' && sb[n - 2] == '\r' && sb[n - 1] == '\n') break;
            if (n > 65536) break;
        }
        return sb.Length == 0 ? null : sb.ToString();
    }

    static byte[] ReadBody(NetworkStream ns, int clen)
    {
        if (clen <= 0) return new byte[0];
        if (clen > 1048576) clen = 1048576;
        byte[] body = new byte[clen];
        int read = 0;
        while (read < clen)
        {
            int r = ns.Read(body, read, clen - read);
            if (r <= 0) break;
            read += r;
        }
        if (read < clen) Array.Resize(ref body, read);
        return body;
    }

    static string GetCookie(string header, string name)
    {
        if (string.IsNullOrEmpty(header)) return "";
        foreach (string part in header.Split(';'))
        {
            string s = part.Trim();
            int eq = s.IndexOf('=');
            if (eq > 0 && s.Substring(0, eq).Trim() == name) return s.Substring(eq + 1).Trim();
        }
        return "";
    }

    static string FormValue(string body, string name)
    {
        if (string.IsNullOrEmpty(body)) return "";
        foreach (string kv in body.Split('&'))
        {
            int eq = kv.IndexOf('=');
            if (eq > 0 && kv.Substring(0, eq) == name)
            {
                string v = kv.Substring(eq + 1).Replace('+', ' ');
                try { return Uri.UnescapeDataString(v); } catch { return v; }
            }
        }
        return "";
    }

    static string JsonString(string json, string key)
    {
        try
        {
            var d = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>;
            if (d != null && d.ContainsKey(key) && d[key] != null) return d[key].ToString();
        }
        catch { }
        return "";
    }

    // 最近几条原始记录（首次打开），或某个序号之后的新记录（轮询用）
    static string HistoryJson(int n, long after)
    {
        var arr = new List<object>();
        try
        {
            string file = Path.Combine(_dir, "memory.jsonl");
            if (File.Exists(file))
            {
                string[] lines = File.ReadAllLines(file, Encoding.UTF8);
                int start;
                if (after > 0) start = (int)Math.Min(after, lines.Length);
                else start = Math.Max(0, lines.Length - n * 2);
                var ser = new JavaScriptSerializer();
                for (int i = start; i < lines.Length; i++)
                {
                    if (lines[i].Trim() == "") continue;
                    var d = ser.DeserializeObject(lines[i]) as Dictionary<string, object>;
                    if (d == null || !d.ContainsKey("role") || !d.ContainsKey("content")) continue;
                    arr.Add(new Dictionary<string, object> {
                        { "seq", i + 1 },
                        { "role", d["role"] },
                        { "content", d["content"] }
                    });
                }
            }
        }
        catch { }
        var wrap = new Dictionary<string, object>();
        wrap["name"] = NameProvider != null ? NameProvider() : "她";
        wrap["ready"] = ReadyCheck != null ? ReadyCheck() : true;
        wrap["msgs"] = arr;
        return new JavaScriptSerializer().Serialize(wrap);
    }

    // 从 URL 里取一个数字参数，比如 ?after=12
    static long QueryLong(string path, string key)
    {
        int qi = path.IndexOf('?');
        if (qi < 0) return 0;
        foreach (string kv in path.Substring(qi + 1).Split('&'))
        {
            int eq = kv.IndexOf('=');
            if (eq > 0 && kv.Substring(0, eq) == key)
            {
                long v;
                if (long.TryParse(kv.Substring(eq + 1), out v)) return v;
            }
        }
        return 0;
    }

    // ---------- 发送 ----------

    static void WriteChunkedHead(NetworkStream ns)
    {
        string head = "HTTP/1.1 200 OK\r\n"
                    + "Content-Type: text/event-stream; charset=utf-8\r\n"
                    + "Cache-Control: no-cache\r\n"
                    + "X-Accel-Buffering: no\r\n"
                    + "Transfer-Encoding: chunked\r\n"
                    + "Connection: close\r\n\r\n";
        byte[] hb = Encoding.ASCII.GetBytes(head);
        ns.Write(hb, 0, hb.Length);
        ns.Flush();
    }

    static void WriteChunk(NetworkStream ns, string text)
    {
        byte[] data = Encoding.UTF8.GetBytes(text);
        byte[] hb = Encoding.ASCII.GetBytes(data.Length.ToString("x") + "\r\n");
        ns.Write(hb, 0, hb.Length);
        ns.Write(data, 0, data.Length);
        ns.Write(new byte[] { 13, 10 }, 0, 2);
        ns.Flush();
    }

    static void EndChunked(NetworkStream ns)
    {
        byte[] end = Encoding.ASCII.GetBytes("0\r\n\r\n");
        ns.Write(end, 0, end.Length);
        ns.Flush();
    }

    static void SendRedirect(NetworkStream ns, string location, string cookie)
    {
        string head = "HTTP/1.1 302 Found\r\n"
                    + "Location: " + location + "\r\n"
                    + "Set-Cookie: " + cookie + "\r\n"
                    + "Content-Length: 0\r\n"
                    + "Connection: close\r\n\r\n";
        byte[] hb = Encoding.ASCII.GetBytes(head);
        ns.Write(hb, 0, hb.Length);
        ns.Flush();
    }

    static void SendText(NetworkStream ns, int code, string html)
    {
        byte[] body = Encoding.UTF8.GetBytes(html);
        string head = "HTTP/1.1 " + code + " " + (code == 200 ? "OK" : "Error") + "\r\n"
                    + "Content-Type: text/html; charset=utf-8\r\n"
                    + "Content-Length: " + body.Length + "\r\n"
                    + "Cache-Control: no-store\r\n"
                    + "Connection: close\r\n\r\n";
        byte[] hb = Encoding.ASCII.GetBytes(head);
        ns.Write(hb, 0, hb.Length);
        ns.Write(body, 0, body.Length);
        ns.Flush();
    }

    // ---------- 登录页 ----------

    static string BaseStyle()
    {
        return "body{background:#14161a;color:#ededed;font-family:'Microsoft YaHei UI',sans-serif;margin:0}"
             + "*{box-sizing:border-box}"
             + "input{background:#22262d;color:#ededed;border:1px solid #333944;border-radius:8px;padding:12px;font-size:15px;width:100%}"
             + "button{background:#3a6ea5;color:#fff;border:0;border-radius:8px;padding:12px;font-size:15px;width:100%;cursor:pointer}";
    }

    static string LoginPage(string msg, bool locked)
    {
        string m = string.IsNullOrEmpty(msg) ? "" : "<p style='color:#e06c75;font-size:13px;margin:0 0 14px'>" + Esc(msg) + "</p>";
        string dis = locked ? " disabled" : "";
        return "<!DOCTYPE html><html lang='zh' translate='no'><head><meta charset='utf-8'>"
             + "<meta name='google' content='notranslate'>"
             + "<meta name='viewport' content='width=device-width,initial-scale=1,maximum-scale=1'>"
             + "<title>她</title><style>" + BaseStyle()
             + "body{display:flex;align-items:center;justify-content:center;min-height:100vh;padding:24px}"
             + ".box{width:100%;max-width:320px}"
             + "</style></head><body><div class='box'>"
             + "<h2 style='text-align:center;margin:0 0 6px'>她</h2>"
             + "<p style='text-align:center;color:#6e7681;font-size:12px;margin:0 0 22px'>密码在电脑窗口上</p>"
             + m
             + "<form method='post' action='/login'>"
             + "<input type='password' name='pw' placeholder='密码' autocomplete='current-password' autofocus" + dis + ">"
             + "<div style='height:12px'></div>"
             + "<button" + dis + ">进去</button>"
             + "</form></div></body></html>";
    }

    static string NotFoundPage()
    {
        return "<!DOCTYPE html><html lang='en' translate='no'><head><meta charset='utf-8'>"
             + "<meta name='google' content='notranslate'>"
             + "<meta name='viewport' content='width=device-width,initial-scale=1'>"
             + "<title>404 Not Found</title><style>" + BaseStyle()
             + "body{display:flex;align-items:center;justify-content:center;height:100vh;text-align:center;padding:0}"
             + "</style></head><body><div style='width:100%;padding:0 16px;box-sizing:border-box'>"
             + "<h1 style='color:#8b939e;font-size:min(11vw,150px);font-weight:normal;margin:0 auto;line-height:1.1;white-space:nowrap'>404 Not Found</h1>"
             + "<p style='color:#5c636e;font-size:min(4.2vw,24px);line-height:1.7;margin:28px auto 0;max-width:560px'>"
             + "The resource you are looking for has been removed, had its name changed, "
             + "or is temporarily unavailable.</p>"
             + "</div></body></html>";
    }

    static string Esc(string s)
    {
        return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("'", "&#39;").Replace("\"", "&quot;");
    }
}
