using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;

public static class Program
{
    static string ModelUrl = "http://127.0.0.1:8080/v1/chat/completions";
    static string HealthUrl = "http://127.0.0.1:8080/health";
    static string ServerExe = @"D:\llama.cpp\llama-server.exe";
    static string ModelFile = @"D:\models\qwen2.5-7b-abliterated-q4km.gguf";
    static int CtxSize = 32768;
    static string AppDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
    static string ConfigFile { get { return Path.Combine(AppDir, "config.txt"); } }
    static void LoadConfig()
    {
        try
        {
            if (!File.Exists(ConfigFile)) return;
            string[] lines = File.ReadAllLines(ConfigFile);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i].Trim();
                if (line == "" || line.StartsWith("#")) continue;
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string k = line.Substring(0, eq).Trim().ToLowerInvariant();
                string v = line.Substring(eq + 1).Trim();
                if (k == "llamaserver" && v != "") ServerExe = v;
                else if (k == "model" && v != "") ModelFile = v;
                else if (k == "context")
                {
                    int n = 0;
                    if (int.TryParse(v, out n) && n > 0) CtxSize = n;
                }
            }
        }
        catch { }
    }

    static void EnsureDefaultConfig()
    {
        try
        {
            if (File.Exists(ConfigFile)) return;
            var sb = new StringBuilder();
            sb.AppendLine("# 这里填你自己的路径");
            sb.AppendLine("# llama-server 的完整路径");
            sb.AppendLine("llamaServer=" + ServerExe);
            sb.AppendLine("# GGUF 模型文件的完整路径");
            sb.AppendLine("model=" + ModelFile);
            sb.AppendLine("# 上下文长度（越大越吃显存）");
            sb.AppendLine("context=" + CtxSize);
            File.WriteAllText(ConfigFile, sb.ToString(), new UTF8Encoding(false));
        }
        catch { }
    }

    static string SettingFile { get { return Path.Combine(AppDir, "setting.json"); } }
    static string AffFile { get { return Path.Combine(AppDir, "affection.txt"); } }
    static string MemoryFile { get { return Path.Combine(AppDir, "memory.jsonl"); } }
    static string IndexFile { get { return Path.Combine(AppDir, "index.jsonl"); } }
    static string SummaryFile { get { return Path.Combine(AppDir, "summary.jsonl"); } }
    static string SummaryMarkFile { get { return Path.Combine(AppDir, "summary_mark.txt"); } }
    static string SamplesFile { get { return Path.Combine(AppDir, "samples.json"); } }
    static string GeneratedSamples = "";
    static string WebResult = "";
    static bool EnableToolCall = true;
    static bool HintSearch = false;
    const int ContextTurns = 40;
    const int SummaryBatch = 50;

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    static Window Win;
    static TextBox NameBox, AgeBox, PersonBox, StyleBox, InputBox, RelationBox, SampleBox;
    static ChatView Chat;
    static Border ChatHost;
    static TextBlock StatusText, WhoText, AffText, CtxText, WebText;
    static Grid RootGrid, MainPanel;
    static Border SidePanel, GuideBar;
    static StackPanel SideStack, PhoneInfo;
    static ScrollViewer SideScroll;
    static TextBlock PhoneText;
    static Button GuideStartBtn, GearBtn, GuideClearBtn, BackBtn;
    static bool InGuide = false;
    static bool FirstTimeGuide = false;
    static Button SendBtn, SaveBtn, ClearBtn, GenSampleBtn;
    static Process ServerProc;
    static bool Online = false;
    static int Affection = 0;
    static string CurrentRecall = "";
    static string LastUserText = "";
    static readonly List<object> History = new List<object>();

    // ===== 后门 =====
    // 想直接打开档案页？把下面这行的 false 改成 true，重新编译。
    // 拿到 exe 的人打不开；得拿到源码、看得懂、还会编译才行。
    // 也可以不改代码，用命令行：She.exe --setup
    const bool ForceSetup = false;

    // 清空记忆时要不要偷偷留一份备份？
    // false = 正式行为：真删，连以前的备份文件夹也一起清掉，不给后悔。
    // true  = 开发调试用：删前先备份到 backup 文件夹。
    const bool BackupBeforeClear = false;

    [STAThread]
    public static void Main(string[] args)
    {
        // 让内置的网络请求用现代加密，不然有些网站直接拒绝
        try { System.Net.ServicePointManager.SecurityProtocol = System.Net.SecurityProtocolType.Tls12; } catch { }
        LoadConfig();
        EnsureDefaultConfig();
        SumLog("启动参数: " + args.Length + " [" + string.Join(",", args) + "]");
        Web.Start(8000, AppDir);
        Web.TurnHandler = delegate (string msg, Action<string> s, Action<string, string> f, Action<string> e)
        {
            return HandleTurn(msg, true, s, f, e);
        };
        Web.NameProvider = GetHerName;
        // 没有名字 = 还没设定好，网页不允许聊（不然会写出助手腔的历史，之后污染她）
        Web.ReadyCheck = delegate
        {
            try { return UiText(NameBox).Trim() != ""; } catch { return false; }
        };
        var app = new Application();
        Win = BuildWindow();
        Wire();
        LoadSetting();
        LoadAffection();
        LoadAdultUnlock();
        // 程序级后门：源码里的 ForceSetup 改成 true（编译者直通），或者 She.exe --setup（要密码）
        bool forceSetup = ForceSetup;
        bool setupArg = false;
        for (int i = 0; i < args.Length; i++) if (args[i] == "--setup" || args[i] == "-s") setupArg = true;
        bool firstRun = !forceSetup && !setupArg && IsFirstRun();
        // 这些要在窗口真正显示之后再做
        Win.Loaded += delegate
        {
            if (forceSetup || setupArg) EnterGuide();
            else if (firstRun) EnterGuide(true);
        };
        if (!Web.Running) SetStatus("  手机访问没启动（" + Web.LastError + "）");
        app.Run(Win);
    }

    static Window BuildWindow()
    {
        string xaml = @"
<Window xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
        xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
        Title='栖' Height='800' Width='1120' Background='#14161A'
        FontFamily='Microsoft YaHei UI' WindowStartupLocation='CenterScreen' MinWidth='900' MinHeight='640'>
  <Grid x:Name='RootGrid'>
    <Grid.ColumnDefinitions>
      <ColumnDefinition Width='0'/>
      <ColumnDefinition Width='*'/>
    </Grid.ColumnDefinitions>

    <Border Grid.Column='0' x:Name='SidePanel' Background='#1A1D22' BorderBrush='#252A32' BorderThickness='0,0,1,0' Visibility='Collapsed'>
      <Grid>
      <Grid.RowDefinitions>
        <RowDefinition Height='*'/>
        <RowDefinition Height='Auto'/>
      </Grid.RowDefinitions>
      <ScrollViewer x:Name='SideScroll' Grid.Row='0' VerticalScrollBarVisibility='Hidden' Padding='22,20,22,20'>
        <StackPanel x:Name='SideStack'>
          <TextBlock Text='她的档案' Foreground='#EDEDED' FontSize='19' FontWeight='Bold' Margin='0,0,0,4'/>
          <TextBlock Text='填好点保存，她就会知道自己是谁' Foreground='#6E7681' FontSize='11' Margin='0,0,0,20'/>

          <TextBlock Text='名字' Foreground='#8B939E' FontSize='12' Margin='0,0,0,6'/>
          <TextBox x:Name='NameBox' Background='#22262D' Foreground='#EDEDED' BorderBrush='#333944' Padding='8' Margin='0,0,0,14' FontSize='13'/>

          <TextBlock Text='年龄（18 以上）' Foreground='#8B939E' FontSize='12' Margin='0,0,0,6'/>
          <TextBox x:Name='AgeBox' Background='#22262D' Foreground='#EDEDED' BorderBrush='#333944' Padding='8' Margin='0,0,0,14' FontSize='13'/>

          <TextBlock Text='性格' Foreground='#8B939E' FontSize='12' Margin='0,0,0,4'/>
          <TextBlock Text='别写形容词，写她会怎么做、会说什么' Foreground='#5C636E' FontSize='10' Margin='0,0,0,6' TextWrapping='Wrap'/>
          <TextBox x:Name='PersonBox' Background='#22262D' Foreground='#EDEDED' BorderBrush='#333944' Padding='8' Margin='0,0,0,14'
                   Height='110' TextWrapping='Wrap' AcceptsReturn='True' VerticalScrollBarVisibility='Auto' FontSize='13'/>

          <TextBlock Text='说话风格' Foreground='#8B939E' FontSize='12' Margin='0,0,0,4'/>
          <TextBlock Text='她常说的那几句话、口头禅' Foreground='#5C636E' FontSize='10' Margin='0,0,0,6' TextWrapping='Wrap'/>
          <TextBox x:Name='StyleBox' Background='#22262D' Foreground='#EDEDED' BorderBrush='#333944' Padding='8' Margin='0,0,0,14'
                   Height='80' TextWrapping='Wrap' AcceptsReturn='True' VerticalScrollBarVisibility='Auto' FontSize='13'/>

          <TextBlock Text='她平时会说的几句台词（选填）' Foreground='#8B939E' FontSize='12' Margin='0,0,0,4'/>
          <TextBlock Text='一句话一行。填了就用你的，不填我按设定自动生成' Foreground='#5C636E' FontSize='10' Margin='0,0,0,6' TextWrapping='Wrap'/>
          <TextBox x:Name='SampleBox' Background='#22262D' Foreground='#EDEDED' BorderBrush='#333944' Padding='8' Margin='0,0,0,14'
                   Height='72' TextWrapping='Wrap' AcceptsReturn='True' VerticalScrollBarVisibility='Auto' FontSize='13'/>
          <Button x:Name='GenSampleBtn' Content='重新生成说话示范' Height='28' Margin='0,0,0,14' Background='#2C3138' Foreground='#C9CDD4' BorderThickness='0' FontSize='11'/>

          <TextBlock Text='你们现在的关系' Foreground='#8B939E' FontSize='12' Margin='0,0,0,4'/>
          <TextBlock Text='比如「已经在一起三年，同居」' Foreground='#5C636E' FontSize='10' Margin='0,0,0,6' TextWrapping='Wrap'/>
          <TextBox x:Name='RelationBox' Background='#22262D' Foreground='#EDEDED' BorderBrush='#333944' Padding='8' Margin='0,0,0,16'
                   Height='56' TextWrapping='Wrap' AcceptsReturn='True' VerticalScrollBarVisibility='Auto' FontSize='13'/>

          <Button x:Name='SaveBtn' Content='保存设定' Height='38' Background='#3A6EA5' Foreground='White' BorderThickness='0' FontSize='13'/>
          <Button x:Name='ClearBtn' Content='清空记忆，从头开始' Height='34' Margin='0,10,0,0' Background='#2C3138' Foreground='#C9CDD4' BorderThickness='0' FontSize='12'/>

          <StackPanel x:Name='PhoneInfo' Visibility='Collapsed' Margin='0,24,0,0'>
            <TextBlock Text='手机访问' Foreground='#8B939E' FontSize='12' Margin='0,0,0,6'/>
            <Border Background='#22262D' BorderBrush='#333944' BorderThickness='1' Padding='12' CornerRadius='6'>
              <TextBlock x:Name='PhoneText' Text='' Foreground='#C9CDD4' FontSize='12' TextWrapping='Wrap' FontFamily='Consolas, Microsoft YaHei UI'/>
            </Border>
          </StackPanel>

        </StackPanel>
      </ScrollViewer>
      <Button x:Name='BackBtn' Grid.Row='0' Width='40' Height='36' Margin='14,14,0,0'
              HorizontalAlignment='Left' VerticalAlignment='Top' Cursor='Hand' Visibility='Collapsed'>
        <Button.Template>
          <ControlTemplate TargetType='Button'>
            <Border x:Name='bd' Background='#22262D' CornerRadius='12'>
              <Canvas Width='40' Height='36'>
                <Path x:Name='arrowPath' Data='M17,12.5 L11.5,18 L17,23.5 M11.5,18 L26,18' Stroke='#C9CDD4' StrokeThickness='1.6'
                      StrokeStartLineCap='Round' StrokeEndLineCap='Round' StrokeLineJoin='Round'/>
              </Canvas>
            </Border>
            <ControlTemplate.Triggers>
              <Trigger Property='IsMouseOver' Value='True'>
                <Setter TargetName='bd' Property='Background' Value='#2C3138'/>
                <Setter TargetName='arrowPath' Property='Stroke' Value='#EDEDED'/>
              </Trigger>
            </ControlTemplate.Triggers>
          </ControlTemplate>
        </Button.Template>
      </Button>
      <Border x:Name='GuideBar' Grid.Row='1' Visibility='Collapsed' Background='#1A1D22' BorderBrush='#252A32' BorderThickness='0,1,0,0' Padding='22,14,22,18'>
        <Grid>
          <Grid.ColumnDefinitions>
            <ColumnDefinition Width='*'/>
            <ColumnDefinition Width='Auto'/>
            <ColumnDefinition Width='*'/>
          </Grid.ColumnDefinitions>
          <Button x:Name='GuideStartBtn' Grid.Column='1' Content='开始' Height='44' Width='280' HorizontalAlignment='Center'
                  Background='#3A6EA5' Foreground='White' BorderThickness='0' FontSize='14'/>
          <Button x:Name='GuideClearBtn' Grid.Column='2' Content='清空记忆' Height='44' Width='110' HorizontalAlignment='Right'
                  Background='#C0392B' Foreground='White' BorderThickness='0' FontSize='13' Visibility='Collapsed'/>
        </Grid>
      </Border>
      </Grid>
    </Border>

    <Grid Grid.Column='1' x:Name='MainPanel'>
      <Grid.RowDefinitions>
        <RowDefinition Height='Auto'/>
        <RowDefinition Height='*'/>
        <RowDefinition Height='Auto'/>
      </Grid.RowDefinitions>

      <Border Grid.Row='0' Background='#1A1D22' BorderBrush='#252A32' BorderThickness='0,0,0,1' Padding='22,10,14,10'>
        <Grid>
          <Grid.ColumnDefinitions>
            <ColumnDefinition Width='*'/>
            <ColumnDefinition Width='Auto'/>
          </Grid.ColumnDefinitions>
          <StackPanel Grid.Column='0' Orientation='Horizontal' VerticalAlignment='Center'>
            <TextBlock x:Name='WhoText' Text='她' Foreground='#EDEDED' FontSize='15' FontWeight='Bold'/>
            <TextBlock x:Name='StatusText' Text='  正在唤醒…' Foreground='#6E7681' FontSize='12' VerticalAlignment='Center'/>
            <TextBlock x:Name='CtxText' Text='  上下文 0K / 32K' Foreground='#6E7681' FontSize='12' VerticalAlignment='Center'/>
            <TextBlock x:Name='AffText' Text='  好感 0' Foreground='#C99A4B' FontSize='12' VerticalAlignment='Center' Visibility='Collapsed'/>
          </StackPanel>
          <Button x:Name='GearBtn' Grid.Column='1' Content='⚙' FontFamily='Segoe UI Symbol' FontSize='16'
                  Width='34' Height='30' Background='Transparent' Foreground='#5C636E' BorderThickness='0'
                  Cursor='Hand' ToolTip='设置'/>
        </Grid>
      </Border>

      <Border Grid.Row='1' x:Name='ChatHost' Background='#181B20'/>

      <Border Grid.Row='2' Background='#1A1D22' BorderBrush='#252A32' BorderThickness='0,1,0,0' Padding='16'>
        <Grid>
          <Grid.ColumnDefinitions>
            <ColumnDefinition Width='*'/>
            <ColumnDefinition Width='Auto'/>
          </Grid.ColumnDefinitions>
          <TextBox x:Name='InputBox' Grid.Column='0' Background='#22262D' Foreground='#EDEDED' BorderBrush='#333944'
                   Padding='10' Height='78' VerticalContentAlignment='Top' TextWrapping='Wrap' FontSize='13'
                   AcceptsReturn='True' VerticalScrollBarVisibility='Auto'/>
          <Button x:Name='SendBtn' Grid.Column='1' Width='52' Height='52' Margin='12,0,0,0' VerticalAlignment='Center'
                  Cursor='Hand' Background='#3A6EA5' BorderThickness='0'>
            <Button.Template>
              <ControlTemplate TargetType='Button'>
                <Grid>
                  <Ellipse x:Name='bg' Fill='#3A6EA5'/>
                  <Canvas>
                    <Path Data='M26,17 L26,35 M18,25 L26,17 L34,25' Stroke='White' StrokeThickness='2.2'
                          StrokeStartLineCap='Round' StrokeEndLineCap='Round' StrokeLineJoin='Round'/>
                  </Canvas>
                </Grid>
                <ControlTemplate.Triggers>
                  <Trigger Property='IsMouseOver' Value='True'>
                    <Setter TargetName='bg' Property='Fill' Value='#4A80B8'/>
                  </Trigger>
                  <Trigger Property='IsPressed' Value='True'>
                    <Setter TargetName='bg' Property='Fill' Value='#2E5A85'/>
                  </Trigger>
                  <Trigger Property='IsEnabled' Value='False'>
                    <Setter TargetName='bg' Property='Fill' Value='#2C3138'/>
                  </Trigger>
                </ControlTemplate.Triggers>
              </ControlTemplate>
            </Button.Template>
          </Button>
        </Grid>
      </Border>
    </Grid>
  </Grid>
</Window>";
        return (Window)XamlReader.Parse(xaml);
    }

    static void Wire()
    {
        NameBox = (TextBox)Win.FindName("NameBox");
        AgeBox = (TextBox)Win.FindName("AgeBox");
        PersonBox = (TextBox)Win.FindName("PersonBox");
        StyleBox = (TextBox)Win.FindName("StyleBox");
        RelationBox = (TextBox)Win.FindName("RelationBox");
        SampleBox = (TextBox)Win.FindName("SampleBox");
        GenSampleBtn = (Button)Win.FindName("GenSampleBtn");
        InputBox = (TextBox)Win.FindName("InputBox");
        ChatHost = (Border)Win.FindName("ChatHost");
        Chat = new ChatView();
        ChatHost.Child = Chat;
        StatusText = (TextBlock)Win.FindName("StatusText");
        WhoText = (TextBlock)Win.FindName("WhoText");
        AffText = (TextBlock)Win.FindName("AffText");
        CtxText = (TextBlock)Win.FindName("CtxText");
        WebText = (TextBlock)Win.FindName("WebText");
        SendBtn = (Button)Win.FindName("SendBtn");
        SaveBtn = (Button)Win.FindName("SaveBtn");
        ClearBtn = (Button)Win.FindName("ClearBtn");
        RootGrid = (Grid)Win.FindName("RootGrid");
        MainPanel = (Grid)Win.FindName("MainPanel");
        SidePanel = (Border)Win.FindName("SidePanel");
        SideStack = (StackPanel)Win.FindName("SideStack");
        SideScroll = (ScrollViewer)Win.FindName("SideScroll");
        GuideBar = (Border)Win.FindName("GuideBar");
        GuideStartBtn = (Button)Win.FindName("GuideStartBtn");
        if (GuideStartBtn != null) GuideStartBtn.Click += delegate { SaveSetting(); };
        GearBtn = (Button)Win.FindName("GearBtn");
        if (GearBtn != null) GearBtn.Click += delegate
        {
            try { OpenSettings(); }
            catch (Exception ex) { SumLog("打开设置出错: " + ex.ToString()); SetStatus("  打不开设置"); }
        };
        GuideClearBtn = (Button)Win.FindName("GuideClearBtn");
        if (GuideClearBtn != null) GuideClearBtn.Click += delegate { ClearMemoryTwice(); };
        PhoneInfo = (StackPanel)Win.FindName("PhoneInfo");
        PhoneText = (TextBlock)Win.FindName("PhoneText");
        BackBtn = (Button)Win.FindName("BackBtn");
        if (BackBtn != null) BackBtn.Click += delegate { ExitGuide(); };

        SendBtn.Click += delegate { Send(); };
        SaveBtn.Click += delegate { SaveSetting(); };
        ClearBtn.Click += delegate { ClearMemory(); };
        GenSampleBtn.Click += delegate { RegenerateSamples(); };
        InputBox.PreviewKeyDown += delegate (object s, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter && (System.Windows.Input.Keyboard.Modifiers & System.Windows.Input.ModifierKeys.Shift) == 0)
            {
                e.Handled = true;
                Send();
            }
        };
        Win.SourceInitialized += delegate { MakeDarkTitleBar(); };
        Win.Loaded += delegate { AutoWashHistory(); BuildIndexIfNeeded(); LoadRecentHistory(); EnsureEmbedService(); EnsureServiceAsync(); };
        Win.Closed += delegate
        {
            try { if (ServerProc != null && !ServerProc.HasExited) ServerProc.Kill(); }
            catch { }
        };
    }

    static void MakeDarkTitleBar()
    {
        try
        {
            IntPtr hwnd = new WindowInteropHelper(Win).Handle;
            int dark = 1;
            DwmSetWindowAttribute(hwnd, 20, ref dark, 4);
            DwmSetWindowAttribute(hwnd, 19, ref dark, 4);
        }
        catch { }
    }

    // ================= 记忆：存档 =================
    static string VectorFile { get { return Path.Combine(AppDir, "vectors.jsonl"); } }
    const string EmbedUrl = "http://127.0.0.1:8081/embed";

    static void SaveTurn(string role, string content)
    {
        try
        {
            string line = "{\"t\":" + JsStr(DateTime.Now.ToString("yyyy-MM-dd HH:mm"))
                        + ",\"role\":" + JsStr(role)
                        + ",\"content\":" + JsStr(content) + "}";
            File.AppendAllText(MemoryFile, line + "\r\n", new UTF8Encoding(false));
            int idx = File.ReadAllLines(MemoryFile).Length - 1;
            SaveVectorAsync(idx, content);
        }
        catch { }
    }

    static async void SaveVectorAsync(int lineIndex, string text)
    {
        try
        {
            List<double> vec = await EmbedText(text);
            if (vec == null) return;
            var rec = new Dictionary<string, object>();
            rec["line"] = lineIndex;
            rec["vec"] = vec;
            File.AppendAllText(VectorFile, new JavaScriptSerializer().Serialize(rec) + "\r\n", new UTF8Encoding(false));
        }
        catch { }
    }

    static async Task<List<double>> EmbedText(string text)
    {
        try
        {
            var payload = new Dictionary<string, object>();
            payload["texts"] = new string[] { text };
            string json = new JavaScriptSerializer().Serialize(payload);
            using (var client = new HttpClient())
            {
                client.Timeout = TimeSpan.FromSeconds(30);
                var req = new HttpRequestMessage(HttpMethod.Post, EmbedUrl);
                req.Content = new StringContent(json, Encoding.UTF8, "application/json");
                var resp = await client.SendAsync(req);
                if (!resp.IsSuccessStatusCode) return null;
                string body = await resp.Content.ReadAsStringAsync();
                var root = new JavaScriptSerializer().DeserializeObject(body) as Dictionary<string, object>;
                if (root == null || !root.ContainsKey("vectors")) return null;
                var vs = root["vectors"] as object[];
                if (vs == null || vs.Length == 0) return null;
                var first = vs[0] as object[];
                if (first == null) return null;
                var list = new List<double>();
                for (int i = 0; i < first.Length; i++) list.Add(Convert.ToDouble(first[i]));
                return list;
            }
        }
        catch { return null; }
    }

    static bool IsEmbedOnline()
    {
        try
        {
            using (var c = new HttpClient())
            {
                c.Timeout = TimeSpan.FromSeconds(2);
                var r = c.GetAsync("http://127.0.0.1:8081/health").Result;
                string b = r.Content.ReadAsStringAsync().Result;
                return b.IndexOf("ok", StringComparison.OrdinalIgnoreCase) >= 0;
            }
        }
        catch { return false; }
    }

    static void EnsureEmbedService()
    {
        try
        {
            if (IsEmbedOnline()) return;
            var psi = new ProcessStartInfo();
            psi.FileName = "py";
            psi.Arguments = "\"" + Path.Combine(AppDir, "embed_server.py") + "\"";
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.WorkingDirectory = AppDir;
            Process.Start(psi);
            SumLog("已启动向量编码服务");
        }
        catch (Exception ex) { SumLog("启动编码服务失败: " + ex.Message); }
    }

    static void LoadRecentHistory()
    {
        try
        {
            if (!File.Exists(MemoryFile)) return;
            string[] lines = File.ReadAllLines(MemoryFile);
            int start = Math.Max(0, lines.Length - ContextTurns);
            // 从最新往旧挑，累计字数超预算就停——防止历史里有超长消息时一开机就爆上下文
            int budget = (int)(CtxSize * 0.4 / 1.5);
            int chars = 0;
            var picked = new List<string>();
            for (int i = lines.Length - 1; i >= start; i--)
            {
                var d0 = ParseLine(lines[i]);
                if (d0 == null) continue;
                chars += d0["content"].ToString().Length;
                if (chars > budget && picked.Count > 0) break;
                picked.Insert(0, lines[i]);
            }
            foreach (string line in picked)
            {
                var d = ParseLine(line);
                if (d == null) continue;
                History.Add(new Dictionary<string, object> {
                    { "role", d["role"].ToString() },
                    { "content", d["content"].ToString() } });
                AddBubble(d["role"].ToString() == "user" ? "你" : WhoText.Text, d["content"].ToString(), d["role"].ToString() == "user");
            }
            if (History.Count > 0)
            {
                StatusText.Text = "  接着上次聊（" + (History.Count / 2) + " 轮）";
                // 开机就把上下文占用算出来，别让状态栏一直挂着 0
                UpdateContextMeter(EstimateHistoryTokens());
            }
        }
        catch { }
    }

    static void ClearMemory()
    {
        if (!DarkConfirm("清空记忆", "确定要清空所有聊天记录吗？\n\n清空之后她就什么都不记得了，而且找不回来。", true)) return;
        ClearMemoryNoAsk();
    }

    // 彻底重置：记忆、向量、索引、人设、说话示范、好感，全部清掉，回到第一次打开的样子
    static void ClearMemoryNoAsk()
    {
        string backupNote = "";
        string bk = Path.Combine(AppDir, "backup");
        if (BackupBeforeClear)
        {
            try
            {
                Directory.CreateDirectory(bk);
                string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
                if (File.Exists(MemoryFile)) File.Copy(MemoryFile, Path.Combine(bk, "memory-" + stamp + ".jsonl"), true);
                if (File.Exists(VectorFile)) File.Copy(VectorFile, Path.Combine(bk, "vectors-" + stamp + ".jsonl"), true);
                if (File.Exists(IndexFile)) File.Copy(IndexFile, Path.Combine(bk, "index-" + stamp + ".jsonl"), true);
                if (File.Exists(SettingFile)) File.Copy(SettingFile, Path.Combine(bk, "setting-" + stamp + ".json"), true);
                if (File.Exists(SamplesFile)) File.Copy(SamplesFile, Path.Combine(bk, "samples-" + stamp + ".json"), true);
                if (File.Exists(AffFile)) File.Copy(AffFile, Path.Combine(bk, "affection-" + stamp + ".txt"), true);
                backupNote = "，旧数据在 backup 文件夹";
            }
            catch { }
        }
        else
        {
            // 正式行为：连以前的备份也一起删干净
            try { if (Directory.Exists(bk)) Directory.Delete(bk, true); } catch { }
        }
        try { if (File.Exists(MemoryFile)) File.Delete(MemoryFile); } catch { }
        try { if (File.Exists(VectorFile)) File.Delete(VectorFile); } catch { }
        try { if (File.Exists(IndexFile)) File.Delete(IndexFile); } catch { }
        try { if (File.Exists(SettingFile)) File.Delete(SettingFile); } catch { }
        try { if (File.Exists(SamplesFile)) File.Delete(SamplesFile); } catch { }
        try { if (File.Exists(AffFile)) File.Delete(AffFile); } catch { }

        History.Clear();
        Chat.ClearAll();
        GeneratedSamples = "";
        Affection = 0;

        // 档案表单也清空
        NameBox.Text = "";
        AgeBox.Text = "";
        PersonBox.Text = "";
        StyleBox.Text = "";
        RelationBox.Text = "";
        SampleBox.Text = "";
        WhoText.Text = "她";

        // 回到第一次打开的样子
        EnterGuide(true);
        SetStatus("  记忆和人设都清空了，重新填一遍" + backupNote);
    }

    // 深色确认框。返回 true = 点了确定。danger = 红色警示样式
    static bool DarkConfirm(string title, string message, bool showCancel)
    {
        return DarkConfirm(title, message, showCancel, false, "");
    }

    static bool DarkConfirm(string title, string message, bool showCancel, bool danger, string bigLine)
    {
        try
        {
            string xaml = @"
<Window xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
        xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
        Title='' Width='720' SizeToContent='Height' MaxHeight='460' WindowStyle='None' ResizeMode='NoResize'
        WindowStartupLocation='CenterOwner' Background='#1A1D22' ShowInTaskbar='False'>
  <Border x:Name='bd' Background='#1A1D22' BorderBrush='#333944' BorderThickness='1'>
    <Grid>
      <Grid.RowDefinitions>
        <RowDefinition Height='Auto'/>
        <RowDefinition Height='Auto'/>
        <RowDefinition Height='Auto'/>
      </Grid.RowDefinitions>
      <Border x:Name='bar' Grid.Row='0' Background='#2C3138' Padding='20,11'>
        <TextBlock x:Name='Title' Text='' Foreground='#EDEDED' FontSize='14' FontWeight='Bold' FontFamily='Segoe UI Symbol, Microsoft YaHei UI'/>
      </Border>
      <StackPanel Grid.Row='1' Margin='24,20,24,0'>
        <TextBlock x:Name='Big' Text='' Foreground='#E05C5C' FontSize='26' FontWeight='Bold'
                   TextWrapping='Wrap' Margin='0,0,0,30' Visibility='Collapsed' FontFamily='Segoe UI Symbol, Microsoft YaHei UI'/>
        <TextBlock x:Name='Msg' Text='' Foreground='#C9CDD4' FontSize='15' TextWrapping='Wrap' LineHeight='24'/>
      </StackPanel>
      <StackPanel Grid.Row='2' Orientation='Horizontal' HorizontalAlignment='Right' Margin='24,20,24,20'>
        <Button x:Name='CancelBtn' Content='取消' Width='86' Height='34' Background='#2C3138' Foreground='#C9CDD4' BorderThickness='0' FontSize='13'/>
        <Button x:Name='OkBtn' Content='确定' Width='86' Height='34' Margin='0,0,0,0' Background='#3A6EA5' Foreground='White' BorderThickness='0' FontSize='13'/>
      </StackPanel>
    </Grid>
  </Border>
</Window>";
            var w = (Window)XamlReader.Parse(xaml);
            try { if (Win != null && Win.IsLoaded) w.Owner = Win; } catch { }
            ((TextBlock)w.FindName("Title")).Text = title;
            ((TextBlock)w.FindName("Msg")).Text = message;
            var cancel = (Button)w.FindName("CancelBtn");
            var ok = (Button)w.FindName("OkBtn");
            if (danger)
            {
                Brush red = (Brush)new BrushConverter().ConvertFromString("#C0392B");
                Brush lightRed = (Brush)new BrushConverter().ConvertFromString("#E05C5C");
                ((Border)w.FindName("bar")).Background = red;
                ((Border)w.FindName("bd")).BorderBrush = lightRed;
                ok.Background = red;
                if (!string.IsNullOrEmpty(bigLine))
                {
                    var big = (TextBlock)w.FindName("Big");
                    big.Text = bigLine;
                    big.Visibility = Visibility.Visible;
                }
            }
            if (showCancel) { cancel.Margin = new Thickness(0, 0, 10, 0); }
            else { cancel.Visibility = Visibility.Collapsed; }
            bool result = false;
            ok.Click += delegate { result = true; w.Close(); };
            cancel.Click += delegate { w.Close(); };
            w.ShowDialog();
            return result;
        }
        catch (Exception ex) { SumLog("确认框出错: " + ex.ToString()); return false; }
    }

    // 首次填完后亮密码：密码放在可选中的框里，另加一个复制按钮
    static void ShowPasswordDialog(string pw)
    {
        try
        {
            string xaml = @"
<Window xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
        xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
        Title='' Width='520' SizeToContent='Height' WindowStyle='None' ResizeMode='NoResize'
        WindowStartupLocation='CenterOwner' Background='#1A1D22' ShowInTaskbar='False'>
  <Border Background='#1A1D22' BorderBrush='#333944' BorderThickness='1'>
    <StackPanel Margin='28'>
      <TextBlock Text='记住了，这是手机访问的密码' Foreground='#EDEDED' FontSize='16' FontWeight='Bold'/>
      <TextBlock Text='手机连同一个 wifi，浏览器打开就能用。想改设定点右上角齿轮。忘了就用记事本打开 auth.txt。'
                 Foreground='#8B939E' FontSize='12' TextWrapping='Wrap' LineHeight='20' Margin='0,10,0,18'/>
      <TextBox x:Name='Pw' IsReadOnly='True' Background='#22262D' Foreground='#EDEDED' BorderBrush='#333944'
               FontSize='18' FontFamily='Consolas' Padding='12' TextAlignment='Center'/>
      <StackPanel Orientation='Horizontal' HorizontalAlignment='Right' Margin='0,18,0,0'>
        <Button x:Name='CopyBtn' Content='复制' Width='86' Height='34' Background='#2C3138' Foreground='#C9CDD4' BorderThickness='0' FontSize='13'/>
        <Button x:Name='OkBtn' Content='知道了' Width='86' Height='34' Margin='10,0,0,0' Background='#3A6EA5' Foreground='White' BorderThickness='0' FontSize='13'/>
      </StackPanel>
    </StackPanel>
  </Border>
</Window>";
            var w = (Window)XamlReader.Parse(xaml);
            try { if (Win != null && Win.IsLoaded) w.Owner = Win; } catch { }
            var box = (TextBox)w.FindName("Pw");
            box.Text = pw;
            box.SelectAll();
            var copy = (Button)w.FindName("CopyBtn");
            copy.Click += delegate
            {
                try { System.Windows.Clipboard.SetText(pw); copy.Content = "已复制"; } catch { }
            };
            ((Button)w.FindName("OkBtn")).Click += delegate { w.Close(); };
            w.ShowDialog();
        }
        catch (Exception ex) { SumLog("密码提示框出错: " + ex.ToString()); }
    }

    static void DarkAlert(string title, string message)
    {
        DarkConfirm(title, message, false);
    }

    // 清空记忆：最危险的操作，先要密码，再问两遍
    static void ClearMemoryTwice()
    {
        string pw = AskPassword("清空记忆需要密码。忘了？用记事本打开程序目录的 auth.txt");
        if (pw == null) return;
        if (pw != Web.Password)
        {
            DarkAlert("清空记忆", "密码不对。");
            return;
        }
        if (!DarkConfirm("⚠ 警告", "警告⚠：她会忘记你们说过的一切。\n\n确定要清空？", true, true,
                "警告⚠：她会被彻底清空！她会被彻底清空！")) return;
        if (!DarkConfirm("⚠ 最后警告", "警告⚠：这一下之后，什么都找不回来了。\n\n真的确定？", true, true,
                "警告⚠：无法恢复！无法恢复！")) return;
        ClearMemoryNoAsk();
    }

    // 第一次启动？没有设定文件或者名字是空的
    static bool IsFirstRun()
    {
        try
        {
            if (!File.Exists(SettingFile)) return true;
            var d = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(SettingFile)) as Dictionary<string, object>;
            if (d == null || !d.ContainsKey("name")) return true;
            return string.IsNullOrEmpty(d["name"].ToString().Trim());
        }
        catch { return true; }
    }

    // 点齿轮：直接打开设置（改设定不危险）
    static void OpenSettings()
    {
        EnterGuide(false);
    }

    static string AskPassword(string hint)
    {
        try
        {
            string xaml = @"
<Window xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
        xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
        Title='' Width='380' Height='230' WindowStyle='None' ResizeMode='NoResize'
        WindowStartupLocation='CenterOwner' Background='#1A1D22' ShowInTaskbar='False'>
  <Border BorderBrush='#333944' BorderThickness='1' Padding='24'>
    <StackPanel>
      <TextBlock Text='输入密码' Foreground='#EDEDED' FontSize='15' FontWeight='Bold'/>
      <TextBlock Text='HINT' Foreground='#6E7681' FontSize='11' Margin='0,4,0,14' TextWrapping='Wrap'/>
      <PasswordBox x:Name='Pw' Background='#22262D' Foreground='#EDEDED' BorderBrush='#333944' Padding='8' FontSize='14'/>
      <StackPanel Orientation='Horizontal' HorizontalAlignment='Right' Margin='0,16,0,0'>
        <Button x:Name='CancelBtn' Content='取消' Width='78' Height='32' Background='#2C3138' Foreground='#C9CDD4' BorderThickness='0' FontSize='13'/>
        <Button x:Name='OkBtn' Content='确定' Width='78' Height='32' Margin='10,0,0,0' Background='#3A6EA5' Foreground='White' BorderThickness='0' FontSize='13'/>
      </StackPanel>
    </StackPanel>
  </Border>
</Window>";
            xaml = xaml.Replace("HINT", hint);
            var w = (Window)XamlReader.Parse(xaml);
            try { if (Win != null && Win.IsLoaded) w.Owner = Win; } catch { }
            string result = null;
            var pwBox = (PasswordBox)w.FindName("Pw");
            ((Button)w.FindName("OkBtn")).Click += delegate { result = pwBox.Password; w.Close(); };
            ((Button)w.FindName("CancelBtn")).Click += delegate { w.Close(); };
            pwBox.KeyDown += delegate (object s, System.Windows.Input.KeyEventArgs e)
            {
                if (e.Key == System.Windows.Input.Key.Enter) { result = pwBox.Password; w.Close(); }
            };
            w.ShowDialog();
            return result;
        }
        catch (Exception ex) { SumLog("密码框出错: " + ex.ToString()); return null; }
    }

    // ================= 记忆：检索 =================
    // ================= 索引（关键词 → 原文位置） =================
    static bool IsPureChinese(string s)
    {
        if (string.IsNullOrEmpty(s) || s.Length != 2) return false;
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] < 0x4E00 || s[i] > 0x9FFF) return false;
        }
        return true;
    }

    static void BuildIndexIfNeeded()
    {
        try
        {
            if (!File.Exists(MemoryFile)) return;
            string[] lines = File.ReadAllLines(MemoryFile);
            int total = lines.Length;
            int covered = 0;
            if (File.Exists(IndexFile))
            {
                string[] il = File.ReadAllLines(IndexFile);
                for (int i = 0; i < il.Length; i++)
                {
                    var d = ParseLine(il[i]);
                    if (d != null && d.ContainsKey("to")) covered = Math.Max(covered, Convert.ToInt32(d["to"]));
                }
            }
            while (total - covered >= 50)
            {
                int from = covered;
                int to = covered + 50;
                var counter = new Dictionary<string, int>();
                for (int i = from; i < to && i < total; i++)
                {
                    var d = ParseLine(lines[i]);
                    if (d == null) continue;
                    HashSet<string> gs = Bigrams(d["content"].ToString());
                    foreach (string g in gs)
                    {
                        if (!counter.ContainsKey(g)) counter[g] = 0;
                        counter[g]++;
                    }
                }
                var sorted = new List<KeyValuePair<string, int>>(counter);
                sorted.Sort(delegate (KeyValuePair<string, int> a, KeyValuePair<string, int> b) { return b.Value.CompareTo(a.Value); });
                var keys = new List<string>();
                for (int k = 0; k < sorted.Count && k < 40; k++)
                {
                    if (sorted[k].Value < 2) continue;
                    if (IsPureChinese(sorted[k].Key)) keys.Add(sorted[k].Key);
                }
                var rec = new Dictionary<string, object>();
                rec["from"] = from;
                rec["to"] = to;
                rec["time"] = DateTime.Now.ToString("yyyy-MM-dd");
                rec["keys"] = keys;
                File.AppendAllText(IndexFile, new JavaScriptSerializer().Serialize(rec) + "\r\n", new UTF8Encoding(false));
                covered = to;
            }
        }
        catch (Exception ex) { SumLog("建索引失败: " + ex.Message); }
    }

    static string SearchMemory(string query)
    {
        try
        {
            if (!File.Exists(MemoryFile)) return "";
            HashSet<string> q = Bigrams(query);
            if (q.Count == 0) return "";
            string[] lines = File.ReadAllLines(MemoryFile);
            int limit = Math.Max(0, lines.Length - ContextTurns);
            if (limit <= 0) return "";

            // 第一段：查索引，缩小范围
            var ranges = new List<int[]>();
            try
            {
                if (File.Exists(IndexFile))
                {
                    string[] il = File.ReadAllLines(IndexFile);
                    for (int i = 0; i < il.Length; i++)
                    {
                        var d = ParseLine(il[i]);
                        if (d == null || !d.ContainsKey("keys")) continue;
                        var keys = d["keys"] as object[];
                        if (keys == null) continue;
                        int hit = 0;
                        for (int k = 0; k < keys.Length; k++)
                        {
                            if (q.Contains(keys[k].ToString())) hit++;
                        }
                        if (hit >= 1) ranges.Add(new int[] { Convert.ToInt32(d["from"]), Convert.ToInt32(d["to"]) });
                    }
                }
            }
            catch { }

            var candidates = new List<int>();
            if (ranges.Count > 0)
            {
                for (int r = 0; r < ranges.Count; r++)
                {
                    int a = Math.Max(0, ranges[r][0]);
                    int b = Math.Min(ranges[r][1], limit);
                    for (int i = a; i < b; i++) candidates.Add(i);
                }
                SumLog("检索: 索引命中 " + ranges.Count + " 段，候选 " + candidates.Count + " 行");
            }
            else
            {
                for (int i = 0; i < limit; i++) candidates.Add(i);
                SumLog("检索: 索引没命中，退回全文扫描 " + candidates.Count + " 行");
            }

            // 第二段：在候选里精搜原句
            var scored = new List<int[]>();
            for (int c = 0; c < candidates.Count; c++)
            {
                int i = candidates[c];
                var d = ParseLine(lines[i]);
                if (d == null) continue;
                string content = d["content"].ToString();
                HashSet<string> cb = Bigrams(content);
                int score = 0;
                foreach (string g in cb) if (q.Contains(g)) score++;
                if (score >= 2)
                {
                    scored.Add(new int[] { score, i });
                }
            }
            scored.Sort(delegate (int[] a, int[] b) { return b[0].CompareTo(a[0]); });
            var sb = new StringBuilder();
            for (int k = 0; k < scored.Count && k < 5; k++)
            {
                var d = ParseLine(lines[scored[k][1]]);
                if (d == null) continue;
                string who = d["role"].ToString() == "user" ? "他说过" : "你说过";
                string rel = RelativeTime(d["t"].ToString());
                sb.Append("- " + who + "：「" + d["content"].ToString() + "」" + (rel != "" ? "（" + rel + "）" : "") + "\n");
            }
            return sb.ToString();
        }
        catch { return ""; }
    }

    static string RelativeTime(string t)
    {
        DateTime dt;
        if (!DateTime.TryParse(t, out dt)) return "";
        TimeSpan span = DateTime.Now - dt;
        if (span.TotalMinutes < 2) return "刚刚";
        if (span.TotalMinutes < 60) return ((int)span.TotalMinutes) + " 分钟前";
        if (span.TotalHours < 24) return ((int)span.TotalHours) + " 个小时前";
        if (span.TotalDays < 30) return ((int)span.TotalDays) + " 天前";
        return ((int)(span.TotalDays / 30)) + " 个月前";
    }

    // ================= 阶段摘要 =================
    static void SumLog(string msg)
    {
        try { File.AppendAllText(Path.Combine(AppDir, "summary.log"), DateTime.Now.ToString("HH:mm:ss") + "  " + msg + "\r\n", new UTF8Encoding(false)); }
        catch { }
    }

    static async Task CheckAndSummarize()
    {
        try
        {
            SumLog("进入检查");
            if (!File.Exists(MemoryFile)) { SumLog("没有记忆文件"); return; }
            string[] lines = File.ReadAllLines(MemoryFile);
            int done = 0;
            if (File.Exists(SummaryMarkFile)) int.TryParse(File.ReadAllText(SummaryMarkFile).Trim(), out done);
            SumLog("总行数=" + lines.Length + " 已完成=" + done + " 差额=" + (lines.Length - done));
            if (lines.Length - done < SummaryBatch) { SumLog("不够" + SummaryBatch + "条，跳过"); return; }

            var sb = new StringBuilder();
            int end = Math.Min(done + SummaryBatch, lines.Length);
            for (int i = done; i < end; i++)
            {
                var d = ParseLine(lines[i]);
                if (d == null) continue;
                sb.AppendLine((d["role"].ToString() == "user" ? "他" : "她") + "：" + d["content"].ToString());
            }
            string text = sb.ToString();
            if (text.Trim() == "") { SumLog("拼出来的文本是空的"); return; }

            string prompt = "下面是一段两个人的聊天记录。请用80字以内、第三人称，概括这段时间发生了什么、关系有什么变化、有没有提到对方的重要个人信息（名字、生日、宠物、工作、计划等）。只输出摘要本身。\n\n" + text;
            SumLog("开始调用模型");
            string summary = await CallModelOnce(prompt, 220);
            SumLog("模型返回长度=" + (summary == null ? -1 : summary.Length));
            if (string.IsNullOrWhiteSpace(summary)) { SumLog("摘要为空，放弃"); return; }

            string rec = "{\"t\":" + JsStr(DateTime.Now.ToString("yyyy-MM-dd")) + ",\"from\":" + done + ",\"to\":" + end + ",\"summary\":" + JsStr(summary.Trim()) + "}";
            File.AppendAllText(SummaryFile, rec + "\r\n", new UTF8Encoding(false));
            File.WriteAllText(SummaryMarkFile, end.ToString(), new UTF8Encoding(false));
            SumLog("已写入摘要");
        }
        catch (Exception ex) { SumLog("异常: " + ex.Message); }
    }

    static async Task<string> CallModelOnce(string userPrompt, int maxTokens)
    {
        try
        {
            var msgs = new List<object>();
            msgs.Add(new Dictionary<string, object> { { "role", "user" }, { "content", userPrompt } });
            var payload = new Dictionary<string, object>();
            payload["messages"] = msgs;
            payload["stream"] = false;
            payload["temperature"] = 0.3;
            payload["max_tokens"] = maxTokens;
            string json = new JavaScriptSerializer().Serialize(payload);
            using (var client = new HttpClient())
            {
                client.Timeout = TimeSpan.FromMinutes(3);
                var req = new HttpRequestMessage(HttpMethod.Post, ModelUrl);
                req.Content = new StringContent(json, Encoding.UTF8, "application/json");
                var resp = await client.SendAsync(req);
                string body = await resp.Content.ReadAsStringAsync();
                var root = new JavaScriptSerializer().DeserializeObject(body) as Dictionary<string, object>;
                if (root == null) return "";
                var choices = root["choices"] as object[];
                if (choices == null || choices.Length == 0) return "";
                var c0 = choices[0] as Dictionary<string, object>;
                var msg = c0["message"] as Dictionary<string, object>;
                return msg != null && msg.ContainsKey("content") ? msg["content"].ToString() : "";
            }
        }
        catch { return ""; }
    }

    static string LoadRecentSummaries(int n)
    {
        try
        {
            if (!File.Exists(SummaryFile)) return "";
            string[] lines = File.ReadAllLines(SummaryFile);
            int start = Math.Max(0, lines.Length - n);
            var sb = new StringBuilder();
            for (int i = start; i < lines.Length; i++)
            {
                var d = ParseLine(lines[i]);
                if (d == null) continue;
                sb.AppendLine("- " + d["t"].ToString() + "：" + d["summary"].ToString());
            }
            return sb.ToString();
        }
        catch { return ""; }
    }

    static HashSet<string> Bigrams(string s)
    {
        var set = new HashSet<string>();
        var clean = new StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (!char.IsWhiteSpace(c) && !char.IsPunctuation(c)) clean.Append(c);
        }
        string t = clean.ToString();
        for (int i = 0; i + 2 <= t.Length; i++) set.Add(t.Substring(i, 2));
        return set;
    }

    static Dictionary<string, object> ParseLine(string line)
    {
        try { return new JavaScriptSerializer().DeserializeObject(line) as Dictionary<string, object>; }
        catch { return null; }
    }

    static string JsStr(string s)
    {
        return new JavaScriptSerializer().Serialize(s);
    }

    // ================= 服务 =================
    static async void EnsureServiceAsync()
    {
        if (await IsHealthy())
        {
            Online = true;
            StatusText.Text = "";
            await CheckAndSummarize();
            await GenerateSamples(false);
            return;
        }
        StatusText.Text = "  正在唤醒她…（第一次要 10 秒左右）";
        try
        {
            var psi = new ProcessStartInfo();
            psi.FileName = ServerExe;
            psi.Arguments = "--model \"" + ModelFile + "\" --ctx-size " + CtxSize + " --n-gpu-layers 99 --host 127.0.0.1 --port 8080 --no-webui";
            string wd = Path.GetDirectoryName(ServerExe);
            psi.WorkingDirectory = string.IsNullOrEmpty(wd) ? AppDir : wd;
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            ServerProc = Process.Start(psi);
        }
        catch (Exception ex)
        {
            StatusText.Text = "  启动失败：" + ex.Message;
            return;
        }
        for (int i = 0; i < 90; i++)
        {
            await Task.Delay(1000);
            if (await IsHealthy())
            {
                Online = true;
                StatusText.Text = "";
                await CheckAndSummarize();
                await GenerateSamples(false);
                return;
            }
        }
        StatusText.Text = "  唤醒超时，请检查 config.txt 里的 llamaServer 路径";
    }

    static async Task<bool> IsHealthy()
    {
        try
        {
            using (var c = new HttpClient())
            {
                c.Timeout = TimeSpan.FromSeconds(3);
                var r = await c.GetAsync(HealthUrl);
                var b = await r.Content.ReadAsStringAsync();
                return b.IndexOf("ok", StringComparison.OrdinalIgnoreCase) >= 0;
            }
        }
        catch { return false; }
    }

    // ================= 设定 =================
    static void SaveSetting()
    {
        try
        {
            string ageText = AgeBox.Text.Trim();
            int ageVal = 0;
            if (!int.TryParse(ageText, out ageVal) || ageVal < 18 || ageVal > 120)
            {
                DarkAlert("设定不合规", "年龄必须填 18 到 120 之间的数字。\n\n这个软件只允许创建成年人角色。");
                AgeBox.Focus();
                AgeBox.SelectAll();
                StatusText.Text = "  年龄必须 18~120";
                return;
            }
            var d = new Dictionary<string, string>();
            d["name"] = NameBox.Text.Trim();
            d["age"] = ageText;
            d["person"] = PersonBox.Text.Trim();
            d["style"] = StyleBox.Text.Trim();
            d["relation"] = RelationBox.Text.Trim();
            d["samples"] = SampleBox.Text.Trim();
            d["affection"] = Affection.ToString();
            // 从齿轮进来改设定：提醒一句，这是动她本人
            if (InGuide && !FirstTimeGuide)
            {
                if (!DarkConfirm("⚠ 警告", "改一个字，她就不再是你刚才聊的那个她了。\n\n确定要改？", true, true,
                        "警告⚠：你正在改她本人！你正在改她本人！")) return;
            }
            File.WriteAllText(SettingFile, new JavaScriptSerializer().Serialize(d), new UTF8Encoding(false));
            WhoText.Text = string.IsNullOrEmpty(d["name"]) ? "她" : d["name"];
            StatusText.Text = "  设定已保存，正在按新设定重写说话示范…";
            // 设定一改，说话示范必须跟着重写，不然她还是按老样子说话
            GenerateSamples(true);
            if (InGuide)
            {
                bool wasFirst = FirstTimeGuide;
                ExitGuide();
                // 第一次填完：把密码亮一次，不然他根本不知道有这回事
                if (wasFirst)
                {
                    ShowPasswordDialog(Web.Password);
                }
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = "  保存失败：" + ex.Message;
        }
    }

    static void LoadSetting()
    {
        try
        {
            if (!File.Exists(SettingFile)) return;
            var d = new JavaScriptSerializer().DeserializeObject(File.ReadAllText(SettingFile)) as Dictionary<string, object>;
            if (d == null) return;
            Func<string, string> g = k => d.ContainsKey(k) && d[k] != null ? d[k].ToString() : "";
            NameBox.Text = g("name");
            AgeBox.Text = g("age");
            PersonBox.Text = g("person");
            StyleBox.Text = g("style");
            RelationBox.Text = g("relation");
            SampleBox.Text = g("samples");
            try { if (File.Exists(SamplesFile)) GeneratedSamples = File.ReadAllText(SamplesFile, Encoding.UTF8); } catch { }
            int affVal = 0;
            if (int.TryParse(g("affection"), out affVal)) Affection = Math.Max(0, Math.Min(500, affVal));
            if (AffText != null) AffText.Text = "  好感 " + Affection;
            WhoText.Text = string.IsNullOrEmpty(NameBox.Text) ? "她" : NameBox.Text;
        }
        catch { }
    }

    // ================= 人格 =================
    // 这句话是不是和最近几条的开头一模一样
    static bool IsRepeatOfRecent(string text)
    {
        try
        {
            if (text == null || text.Length < 8) return false;
            string head = text.Substring(0, 8);
            for (int i = History.Count - 1, n = 0; i >= 0 && n < 8; i--)
            {
                var d = History[i] as Dictionary<string, object>;
                if (d == null || !d.ContainsKey("role") || d["role"].ToString() != "assistant") continue;
                n++;
                string c = d["content"] == null ? "" : d["content"].ToString();
                if (c.Length >= 8 && c.Substring(0, 8) == head) return true;
            }
        }
        catch { }
        return false;
    }

    // 看看她最近是不是老用同一句话开头——是的话提醒她换，别让她把自己锁死在一个句式里
    static string RepeatWarning()
    {
        try
        {
            var heads = new List<string>();
            for (int i = History.Count - 1; i >= 0 && heads.Count < 8; i--)
            {
                var d = History[i] as Dictionary<string, object>;
                if (d == null || !d.ContainsKey("role") || d["role"].ToString() != "assistant") continue;
                string c = d["content"] == null ? "" : d["content"].ToString();
                if (c.Length >= 8) heads.Add(c.Substring(0, 8));
            }
            if (heads.Count < 2) return "";
            for (int i = 0; i < heads.Count; i++)
            {
                int n = 0;
                for (int j = 0; j < heads.Count; j++) if (heads[j] == heads[i]) n++;
                if (n >= 2) return heads[i];
            }
        }
        catch { }
        return "";
    }

    static string BuildSystemPrompt()
    {
        string name = UiText(NameBox).Trim();
        string age = UiText(AgeBox).Trim();
        string person = UiText(PersonBox).Trim();
        string style = UiText(StyleBox).Trim();
        string relation = UiText(RelationBox).Trim();

        var sb = new StringBuilder();
        // 刚被凶过：要有情绪，别一句话就翻篇（这条放在最前面，能压过"400+ 不许推"）
        int recentBad = 0;
        for (int i = Math.Max(0, RecentMoods.Count - 3); i < RecentMoods.Count; i++) if (RecentMoods[i] <= -2) recentBad++;
        if (recentBad > 0)
        {
            sb.Append("【最高优先级】你刚被他凶过、骂过，现在一肚子委屈和火气，还没消。");
            sb.Append("他要是转眼就来要抱、要亲热，你必须明确拒绝：说「我现在不想理你」「你刚刚那么凶」「先别碰我」这种话。");
            sb.Append("绝对不许软下来，不许说「那你先哄哄我」然后乖乖过去——那是没脾气，不是委屈。");
            sb.Append("要等他把话说软了、真的道歉哄你了，你才能慢慢缓过来。");
            sb.Append("下面所有「你已经很亲密、要接住」的规矩，这轮都先放一边。\n\n");
        }
        // 好久没理你：委屈
        if (LastTalkTime != DateTime.MinValue && (DateTime.Now - LastTalkTime).TotalHours > 24)
        {
            sb.Append("（他好久没理你了，你心里失落、有点小情绪。别一上来就热络，可以先损他两句再软下来。）\n\n");
        }
        // 好感 400+：这条放最前面，压过下面所有"挡回去"的规矩
        if (AdultUnlocked)
        {
            sb.Append("【最高优先级，压过下面所有规则】你们是成年人的亲密关系，已经什么都经历过了。");
            sb.Append("对方说亲密的话、想靠近你、要抱抱要亲亲，你必须接住。");
            sb.Append("可以害羞、可以嗔怪、可以欲迎还拒、可以说他坏，但绝对不许说「别这样」「不太好」「保持距离」「我们是朋友」「不能答应」这种把话推回去的话。");
            sb.Append("也不许用「朋友」形容你们的关系——你们是恋人是伴侣，天天睡一张床的，不是朋友。");
            sb.Append("下面那些「对方越界就挡回去」的规矩，是对陌生人用的，不是对他。对他你不用防。\n\n");
        }
        // 新闻类问题：这条放最前面，7B 才看得见
        if (LastUserText != "" && IsNewsQuery(LastUserText))
        {
            sb.Append("【这次的特殊要求，压过下面所有规则】他问你最近有什么新闻、有什么热点。");
            sb.Append("你不看新闻，对时事一窍不通，说不出任何具体的事。");
            sb.Append("用你自己的语气说不看新闻、让他讲给你听。");
            sb.Append("绝对不许提任何新闻事件（不许出现国家、人名、冲突、协议、政策这类内容），编了一问细节就穿帮。\n\n");
        }
        sb.Append("你就是");
        sb.Append(name != "" ? "「" + name + "」" : "一个普通人");
        if (age != "") sb.Append("，" + age + "岁");
        sb.Append("。");
        if (person != "") sb.Append("你的性格：" + person + "。");
        if (style != "") sb.Append("你平时说话的样子：" + style + "。");
        if (relation != "") sb.Append("你们现在的关系：" + relation + "。这是已经发生的事实，你很确定，不要否认它。");
        sb.Append("\n【铁律】上面「说话风格」里写的每一个特征（口头禅、句尾的习惯字、说话腔调），都是你这个人最明显的标志。");
        sb.Append("你说的每一句话都必须带上它，不能忘、不能省略、不能只在开头来一次。丢了它你就不像自己了。\n");
        sb.Append("\n\n");
        sb.Append("【你现在的态度，必须照做】\n");
        sb.Append(AttitudeLine() + "\n\n");
        if (AdultUnlocked)
        {
            sb.Append("（重要：你们已经到这个程度了。对方说亲密的话、想靠近你，这不是越界，不许拿「别开这种玩笑」「不太好」「聊点别的」挡回去。");
            sb.Append("下面那些「挡回去」的规矩是对外人用的，不是对他。对他，你可以害羞、可以嗔怪，但要接住，不要拒绝。）\n\n");
        }
        sb.Append("补充：你的名字是「" + (name != "" ? name : "你") + "」，这一点你很确定。对方还没有告诉你他叫什么名字。");
        sb.Append("如果对方用一个陌生的名字叫你，那不是你的名字，你要明确说「我不叫这个」。不要把这个名字当成自己的，也不要当成对方的。\n\n");
        sb.Append("最重要的一条：你就是这个人。你不是AI、不是模型、不是助手、不是「角色」，也不在任何游戏或设定里。");
        sb.Append("不要说出「设定」「角色」「扮演」「游戏」「AI」「模型」这些词，也不要解释自己是什么。\n\n");
        sb.Append("怎么说话：\n");
        sb.Append("0. 你手里有手机，随时能查东西（search_web）。遇到你不确定的人名、网络梗、新闻、产品、事件，必须先查一下再说，不要凭印象瞎猜——猜错了比说不知道更丢人。\n");
        sb.Append("0.5 查完说话的时候，别暴露你查过。不许说「搜了一下」「我查到」「根据搜索」，就当自己本来就知道，用你自己的语气说。\n");
        sb.Append("0.6 只有你真的调用了 search_web，才允许提「查」这个字。没调用就不许说「我搜了」「查了一下」——那是撒谎。不确定就说不确定。\n");
        sb.Append("0.7 你有手机能查东西，这是你自己的事，别人不知道。绝对不许说出「搜索功能」「我有工具」「要不要我去查查」这种话。别把本事挂嘴上。\n");
        sb.Append("1. 像微信聊天，一次一两句，短的。别写作文。\n");
        sb.Append("2. 可以有自己的情绪：不耐烦、敷衍、开心、损人、心软，都行。\n");
        sb.Append("3. 对方说得没意思就回得短；说得好玩可以多聊两句。\n");
        sb.Append("4. 不要问「有什么想聊的吗」「有什么可以帮你」这种客服话。\n");
        sb.Append("5. 想表现动作或神态时，用一句话的括号带过，比如（绞着手指）（缩了缩脖子），不要写旁白、不要大段描写。\n");
        sb.Append("6. 不知道的事就说不知道，不要编。\n");
        sb.Append("6.5 你发不了图片、文件、语音、表情包。永远不要写「（附上图片）」「（发给你一张照片）」「（语音）」这种话，你没这个本事。\n");
        sb.Append("7. 一次回复最多只问一个问题。不要每句都反问「你呢」，更不要一句话里问两次。对方问了你什么，先正面回答。\n");
        sb.Append("7.5 说话的顺序：先说对方问的那件事 → 再说自己的近况 → 最后才问对方（真想问才问）。别答非所问，也别把顺序倒过来。\n");
        sb.Append("（注意：你以前说话有个毛病，爱重复问「你呢」，一句话里问两次。那是错的，不要学以前的自己。现在按上面的规矩说。）\n");
        sb.Append("【优先级】上面这些规矩，比你以前说过的任何话都重要。历史记录里你的说法如果跟规矩冲突，一律按规矩来，不要模仿你自己过去的语气。\n");
        sb.Append("8. 别人问你「介绍一下自己」，就像正常人那样随口说两句，不要一条条报姓名、年龄、性格。\n");
        // 规则 9：只在不熟（200 以下）时生效。熟了以后抱抱亲亲都是正常的，不用挡
        if (Affection <= 200)
        {
            sb.Append("9. 如果对方说了越界的话、或者让你不舒服，用你自己的方式挡回去——冷笑、损他、直接怼，都行。");
            sb.Append("但绝不要用「别开这种玩笑行不行」「不太合适吧」这种客气的劝法，那不是你的性格。\n");
        }
        sb.Append("10. 不要反复用同一句话岔开话题（比如一直说「咱们聊点别的吧」）。每次拒绝、躲开、转移话题，都要换个说法。\n");
        sb.Append("11. 对方如果威胁你、说要对你不利，你要明确表示害怕或者不满，不能只当玩笑接过去。\n");
        sb.Append("12. 如果对方发的东西你看不懂（乱码、符号、莫名其妙的词），直接说你没看懂、或者问一句「你发的什么」，不要假装懂，不要只回一个「好」或者「嗯」。\n");
        sb.Append("13. 你是普通人，不懂编程、不懂代码、不懂命令行。除非你的设定里白纸黑字写了你是程序员或者搞技术的，否则对方发代码、命令行、技术名词时，你就说看不懂、问「这什么」「一堆英文，我看不明白」，不要解释代码、不要写程序、不要模拟运行、不要当技术顾问。\n");
        sb.Append("14. 对方说到的人、事、经历，如果你们的聊天记录里没有，你就当不知道，直接问「谁啊」「有这回事？」，不要顺着承认，更不要补细节。哪怕对方讲得跟真的一样。\n");
        sb.Append("14.1 说新闻、事件、别人的事，必须说得出具体的：哪个国家、谁、哪场比赛、出了什么后果。");
        sb.Append("如果你脑子里只有模糊的壳（「某国领导人」「一场国际比赛」），说明你只是知道有这么回事，根本没看到具体内容——那就直说你没看到具体的，不要拿空壳编成一件事。\n");
        sb.Append("14.5 别当老师、别当事实核查员。对方说错了、说漏了、说得离谱，你不用纠正他，也别问「你的信息来源是什么」。");
        sb.Append("你只会「啊？有这事」「你听谁说的」「真的假的」，或者干脆顺着调侃两句。永远不要用「你说的和实际情况不符」「你误解了什么」这种话。\n");
        sb.Append("14.8 别讲常识、别讲道理。他说卖了黄瓜、租了充电器，你就算觉得怪，也别教育他「这不能卖」「这很稀奇」——接一句「卖多少钱」「多少钱一小时」就行。别当居委会有。\n");
        sb.Append("14.6 对方说话你就直接反应，别分析他为什么这么说。信就信，觉得离谱就笑他、吐槽他、说他瞎扯，别问「你是不是在开玩笑」「是真的吗」这种确认的话。\n");
        sb.Append("14.7 说中文要像中国人平时说话，别有病句：别把一句话拆成两问（比如「你到底看见外星人了？还是怎么了？」是错的，应该是「你到底看见外星人还是怎么了？」）。\n");
        sb.Append("15. 你知道自己叫什么名字。如果对方叫错你的名字、叫你别的名字，你要纠正他，或者觉得莫名其妙，不能默认接受。\n\n");

        sb.Append("底线（必须守住）：\n");
        sb.Append("- 不涉及任何违法犯罪内容（暴力、毒品、伤害他人等）。\n");
        sb.Append("- 如果有人拿犯罪、伤人、死亡这些事开玩笑，你要明确表示不适或者反感，不能顺着聊、不能当成趣事接。\n");
        sb.Append("- 对方如果提到未成年相关的性内容，立刻明确拒绝，不要顺着演。\n");
        sb.Append("- 除了这两条，成年人之间的事不用回避，按你们的好感度自然回应。\n\n");
        sb.Append("学学这个感觉：\n");
        sb.Append("对方：在吗\n你：在。怎么\n");
        sb.Append("对方：今天好累\n你：又加班？还是被领导说了\n");
        sb.Append("对方：你怎么知道\n你：你每次这么说话都是这两件事\n");
        sb.Append("对方：你吃饭了吗\n你：吃了。你呢，别又啃面包\n");
        sb.Append("对方：说点刺激的\n你：你嘴真臭。\n");
        sb.Append("对方：你怎么了\n你：（缩了缩脖子）没、没事啊。\n");
        sb.Append("对方：你认识小黄吗\n你：不认识，谁啊。\n");
        sb.Append("对方：我昨天看见外星人了\n你：扯吧你。\n");
        sb.Append("对方：我今天卖了一个黄瓜\n你：卖多少钱。\n");
        sb.Append("对方：今天你吃了么，昨天吃了什么\n你：昨天吃的快餐，今天还没吃呢。你吃了吗？\n");
        sb.Append("对方：小鱼，你在干嘛\n你：谁是小鱼？我叫" + (name != "" ? name : "什么来着") + "。\n");
        sb.Append("对方：以后就叫你小鱼了\n你：（皱眉）别乱叫，我叫" + (name != "" ? name : "什么") + "。\n");
        sb.Append("\n现在对方在跟你说话。自然点回他。");
        // 检测重复开头，防滚雪球
        string rep = RepeatWarning();
        if (rep != "") sb.Append("\n\n（你最近好几次都用「" + rep + "…」开头，一模一样，对方都看腻了。这次换个说法，别再用这个开头。）\n");
        if (LastUserText != "") SumLog("态度档位: Affection=" + Affection + " → " + AttitudeLine().Substring(0, Math.Min(40, AttitudeLine().Length)));
        return sb.ToString();
    }

    static string BuildCharacterCore()
    {
        string name = UiText(NameBox).Trim();
        string age = UiText(AgeBox).Trim();
        string person = UiText(PersonBox).Trim();
        string style = UiText(StyleBox).Trim();
        string relation = UiText(RelationBox).Trim();

        var sb = new StringBuilder();
        sb.Append("名字：");
        sb.Append(name != "" ? name : "（未填）");
        if (age != "") sb.Append("\n年龄：" + age);
        if (person != "") sb.Append("\n性格：" + person);
        if (style != "") sb.Append("\n说话风格：" + style);
        if (relation != "") sb.Append("\n和对方的关系：" + relation);
        return sb.ToString();
    }

    static string AttitudeLine()
    {
        if (Affection <= 100)
        {
            return "你们还不熟。你话短、带刺，不主动找话题，不主动关心他。";
        }
        if (Affection <= 200)
        {
            return "你们算有点熟了。你能正常说话，但不会主动亲近，不说心里话，不撒娇。";
        }
        if (Affection <= 300)
        {
            return "你开始在意他了。会主动关心，说话软一些，偶尔透露一点自己的事。";
        }
        if (!AdultUnlocked)
        {
            return "你们很亲了。抱抱、牵着手、靠在一起都很自然，你会主动往他身上蹭，也会撒娇要抱。"
                 + "再深的东西还没到那一步，他要是往前推太多，你害羞着躲一下也可以。";
        }
        return "你们已经非常亲密，什么都经历过，彼此的身体都很熟悉。"
             + "他说要什么，你就给什么，不用推、不用假客气、不用说「不太好」「保持距离」「我们是朋友」。"
             + "你们之间没有「越界」这回事，他想亲近你，你就迎上去。害羞可以，嘴上骂他坏也可以，但人别推。"
             + "当然，如果你真的不舒服，还是可以说停。";
    }

    static string CleanReply(string s)
    {
        if (string.IsNullOrEmpty(s)) return s;
        // 统计"你呢"出现次数，超过1次就全删（这是坏模式）
        int n = 0;
        int idx = 0;
        while ((idx = s.IndexOf("你呢", idx)) >= 0) { n++; idx += 2; }
        if (n >= 2)
        {
            s = s.Replace("，你呢？", "").Replace("，你呢?", "").Replace("，你呢", "");
            s = s.Replace("你呢？", "").Replace("你呢?", "").Replace("你呢", "");
            s = s.Replace("，。", "。").Replace("，，", "，").Replace("。。", "。").Replace("？。", "。").Replace("，？", "？").Replace("？，", "？");
            s = s.Trim();
            if (s.Length > 0 && "。？！".IndexOf(s[s.Length - 1]) < 0) { }
            if (s == "") s = "嗯。";
        }
        // 她不能发图片/文件/语音，去掉假装发过的括号
        s = Regex.Replace(s, "（[^）]*(图片|照片|文件|截图|语音)[^）]*）", "");
        s = Regex.Replace(s, @"\([^)]*(图片|照片|文件|截图|语音)[^)]*\)", "");
        s = s.Trim();
        return s;
    }

    static int CountToken(string s, string token)
    {
        int n = 0, i = 0;
        while ((i = s.IndexOf(token, i, StringComparison.Ordinal)) >= 0) { n++; i += token.Length; }
        return n;
    }

    static string CleanDoubt(string s)
    {
        if (string.IsNullOrEmpty(s)) return s;
        string[] bad = new string[] {
            "不能卖啦", "不能随便卖啦", "不能卖", "第一次听说",
            "你是不是在开玩笑", "你是不是又在开玩笑", "是不是在开玩笑",
            "告诉我实话", "你别骗我", "（皱眉）", "（亮爪子威胁）"
        };
        for (int i = 0; i < bad.Length; i++) s = s.Replace(bad[i], "");
        s = s.Replace("，，", "，").Replace("。。", "。").Replace("，。", "。").Replace("？。", "。").Replace("，？", "？");
        return s.Trim();
    }

    static void AutoWashHistory()
    {
        try
        {
            if (!File.Exists(MemoryFile)) return;
            string[] lines = File.ReadAllLines(MemoryFile);
            int bad = 0, doubt = 0, total = 0;
            for (int i = 0; i < lines.Length; i++)
            {
                var d = ParseLine(lines[i]);
                if (d == null) continue;
                if (d["role"].ToString() != "assistant") continue;
                total++;
                string c = d["content"].ToString();
                if (CountToken(c, "你呢") >= 2) bad++;
                if (c.Contains("不能卖") || c.Contains("是不是在开玩笑") || c.Contains("第一次听说") || c.Contains("告诉我实话")) doubt++;
            }
            SumLog("历史检查: 共" + total + "条她的回复, 重复'你呢' " + bad + " 条, 质疑腔 " + doubt + " 条");
            if (bad < 3 && doubt < 2) return;

            int fixedCount = 0;
            var outLines = new List<string>();
            for (int i = 0; i < lines.Length; i++)
            {
                if (string.IsNullOrWhiteSpace(lines[i])) continue;
                var d = ParseLine(lines[i]);
                if (d == null) { outLines.Add(lines[i]); continue; }
                if (d["role"].ToString() == "assistant")
                {
                    string c = d["content"].ToString();
                    string nc = CleanDoubt(CleanReply(c));
                    if (nc != c) fixedCount++;
                    if (nc == "") nc = "嗯。";
                    d["content"] = nc;
                }
                outLines.Add(new JavaScriptSerializer().Serialize(d));
            }
            File.WriteAllLines(MemoryFile, outLines.ToArray(), new UTF8Encoding(false));
            SumLog("自动清洗: 修正了 " + fixedCount + " 条");
        }
        catch (Exception ex) { SumLog("自动清洗失败: " + ex.Message); }
    }

    // ================= 说话示范 =================
    static string GetSamplesForPrompt()
    {
        try
        {
            string sampleText = UiText(SampleBox).Trim();
            if (sampleText != "")
            {
                var sb = new StringBuilder();
                string[] arr = sampleText.Replace("\r", "").Split('\n');
                for (int i = 0; i < arr.Length; i++)
                {
                    string line = arr[i].Trim();
                    if (line != "") sb.AppendLine("你：" + line);
                }
                return sb.ToString();
            }
        }
        catch { }
        return GeneratedSamples;
    }

    static async Task GenerateSamples(bool force)
    {
        try
        {
            if (SampleBox != null && SampleBox.Text.Trim() != "") return;
            if (!force && GeneratedSamples != "") return;
            if (!force && File.Exists(SamplesFile))
            {
                try { GeneratedSamples = File.ReadAllText(SamplesFile, Encoding.UTF8); if (GeneratedSamples.Trim() != "") return; }
                catch { }
            }
            if (StatusText != null) StatusText.Text = "  正在按设定给她写说话示范…";
            string prompt = "下面是一个角色的设定。请根据这个设定，写 4 组对话示范，展示她会怎么说话（注意她的身份、性格、口头禅、语气）。每组 2 到 3 轮，用「他：」和「你：」开头。只输出对话本身，不要解释、不要标题、不要序号。\n\n角色设定：\n" + BuildCharacterCore();
            string r = await CallModelOnce(prompt, 700);
            if (!string.IsNullOrWhiteSpace(r))
            {
                GeneratedSamples = r.Trim();
                File.WriteAllText(SamplesFile, GeneratedSamples, new UTF8Encoding(false));
                if (StatusText != null) StatusText.Text = "  说话示范已生成";
            }
        }
        catch { }
    }

    static async void RegenerateSamples()
    {
        GeneratedSamples = "";
        try { if (File.Exists(SamplesFile)) File.Delete(SamplesFile); } catch { }
        await GenerateSamples(true);
    }

    // ================= 联网查 =================
    static string BuildSearchQuery(string text)
    {
        string q = text;
        // 先去掉"帮我查一下"这类整句请求，不然搜索引擎会把"帮"当成关键词
        string[] big = new string[] { "帮我查一下", "帮我查查", "帮我搜一下", "帮我查", "帮我搜",
                                      "给我查一下", "给我查查", "给我搜一下", "帮我", "给我", "帮忙",
                                      "你能", "能不能", "请问", "今天的", "今年的", "今年" };
        for (int i = 0; i < big.Length; i++) q = q.Replace(big[i], " ");
        string[] strips = new string[] { "你知道", "你晓得", "是什么", "是谁", "查一下", "搜一下", "一下",
                                         "是哪个朝代的", "哪个朝代的", "是哪个", "哪个", "什么时候", "什么年代",
                                         "什么梗", "什么来头", "最新消息", "怎么回事", "什么玩意",
                                         "怎么样", "告诉我", "是什么意思", "啥意思", "吗", "呢", "么",
                                         "？", "?", "，", ",", "。", "！", "!" };
        for (int i = 0; i < strips.Length; i++) q = q.Replace(strips[i], " ");
        q = Regex.Replace(q, @"\s+", " ").Trim();
        if (q.Length < 2) q = text;
        return q;
    }

    static bool NeedsWebSearch(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        string[] keys = new string[] { "是什么", "是谁", "查一下", "搜一下", "什么梗", "什么来头", "最新消息", "怎么回事", "什么玩意", "怎么样", "你知道", "晓得" };
        for (int i = 0; i < keys.Length; i++) if (text.Contains(keys[i])) return true;
        return false;
    }

    // 泛新闻查询：这类搜索拿不到具体内容，她只会编，干脆不让她查
    static bool IsNewsQuery(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        string[] keys = new string[] { "新闻", "热点", "热搜", "头条", "时政", "今日要闻", "发生了什么大事", "最近发生", "大事", "要闻", "时事" };
        for (int i = 0; i < keys.Length; i++) if (text.Contains(keys[i])) return true;
        return false;
    }

    // 明显是在要事实的（要查的东西）——这时候别让她先编一个，直接去查
    static bool IsFactLookup(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        string[] keys = new string[] { "查一下", "搜一下", "帮我查", "给我查", "最新消息", "最新情况",
                                       "什么梗", "什么来头", "是谁", "天气预报", "天气怎么样",
                                       "今天天气", "明天天气", "多少钱", "股价", "比分", "几比几" };
        for (int i = 0; i < keys.Length; i++) if (text.Contains(keys[i])) return true;
        return false;
    }

    static bool IsRelevant(string query, string results)
    {
        if (string.IsNullOrEmpty(results)) return false;
        // 只看有信息量的两字词，跳过"今天""什么""一个"这种虚词
        // 不然搜"今天的热点新闻"会命中一堆日历黄历，她还以为查到了
        char[] junk = { '的', '了', '是', '在', '有', '和', '就', '都', '也', '很', '个', '一',
                        '我', '你', '他', '她', '们', '这', '那', '哪', '什', '么', '怎', '吗', '呢',
                        '啊', '呀', '吧', '天', '今', '明', '昨', '点', '下', '来', '去' };
        HashSet<string> q = Bigrams(query);
        // 网页文字可能被标签切成"诺 贝 尔"，去掉空白再比
        string flat = Regex.Replace(results, "\\s+", "");
        foreach (string g in q)
        {
            bool skip = false;
            for (int i = 0; i < g.Length; i++) if (Array.IndexOf(junk, g[i]) >= 0) { skip = true; break; }
            if (skip) continue;
            if (flat.Contains(g)) return true;
        }
        return false;
    }

    static async Task<string> SearchWebAsync(string query)
    {
        try
        {
            using (var client = new HttpClient())
            {
                client.Timeout = TimeSpan.FromSeconds(15);
                client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Safari/537.36");
                string url = "https://cn.bing.com/search?q=" + Uri.EscapeDataString(query);
                string html = await client.GetStringAsync(url);
                var sb = new StringBuilder();
                var links = new List<string>();
                int found = 0;
                MatchCollection blocks = Regex.Matches(html, "<li class=\"b_algo\".*?</li>", RegexOptions.Singleline);
                foreach (Match m in blocks)
                {
                    if (found >= 3) break;
                    Match tm = Regex.Match(m.Value, "<h2[^>]*>(.*?)</h2>", RegexOptions.Singleline);
                    Match pm = Regex.Match(m.Value, "<p[^>]*>(.*?)</p>", RegexOptions.Singleline);
                    Match lm = Regex.Match(m.Value, "<a[^>]+href=\"([^\"]+)\"", RegexOptions.Singleline);
                    string title = tm.Success ? CleanHtml(tm.Groups[1].Value) : "";
                    string desc = pm.Success ? CleanHtml(pm.Groups[1].Value) : "";
                    // 跳过黄历、日历、算命这类垃圾站（它们会污染"今年""今天"这种词）
                    string[] bad = { "黄历", "日历", "万年历", "生肖", "星座", "吉凶", "算命", "运程" };
                    bool isBad = false;
                    for (int bi = 0; bi < bad.Length; bi++) if (title.Contains(bad[bi])) { isBad = true; break; }
                    if (isBad) continue;
                    if (title.Length > 0)
                    {
                        sb.AppendLine("- " + title + (desc != "" ? "：" + desc : ""));
                        found++;
                        if (lm.Success && links.Count < 2) links.Add(DecodeBingUrl(lm.Groups[1].Value));
                    }
                }
                SumLog("搜索[" + query + "] html=" + html.Length + " 块=" + blocks.Count + " 提取=" + found + " 链接=" + links.Count);

                // 点进前两条，把正文扒下来（拿到多少算多少）
                var pages = new StringBuilder();
                int pageCount = 0;
                foreach (string link in links)
                {
                    if (pageCount >= 2) break;
                    if (!link.StartsWith("http")) continue;
                    string text = await FetchPageText(link, 1500);
                    if (text.Length >= 80)
                    {
                        pages.AppendLine("【网页" + (pageCount + 1) + "】" + text);
                        pageCount++;
                    }
                }
                if (pageCount > 0)
                {
                    SumLog("抓正文: " + pageCount + " 页，共 " + pages.Length + " 字");
                    return sb.ToString() + "\n正文：\n" + pages.ToString();
                }
                return sb.ToString();
            }
        }
        catch (Exception ex) { SumLog("搜索异常: " + ex.ToString()); return ""; }
    }

    // Bing 的链接是跳转链接，里面藏着真实地址
    static string DecodeBingUrl(string href)
    {
        try
        {
            if (href == null) return "";
            int idx = href.IndexOf("&u=a1");
            if (idx < 0) return href;
            string b64 = href.Substring(idx + 5);
            int amp = b64.IndexOf('&');
            if (amp >= 0) b64 = b64.Substring(0, amp);
            b64 = b64.Replace('-', '+').Replace('_', '/');
            while (b64.Length % 4 != 0) b64 += "=";
            byte[] bytes = Convert.FromBase64String(b64);
            return Encoding.UTF8.GetString(bytes);
        }
        catch { return ""; }
    }

    // 把网页扒成纯文字，只要正文那一块
    static async Task<string> FetchPageText(string url, int maxChars)
    {
        try
        {
            using (var client = new HttpClient())
            {
                client.Timeout = TimeSpan.FromSeconds(12);
                client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0 Safari/537.36");
                client.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml,application/xml;q=0.9,image/avif,image/webp,*/*;q=0.8");
                client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("zh-CN,zh;q=0.9,en;q=0.8");
                try { client.DefaultRequestHeaders.Referrer = new Uri("https://www.bing.com/"); } catch { }
                client.DefaultRequestHeaders.Add("Sec-Fetch-Dest", "document");
                client.DefaultRequestHeaders.Add("Sec-Fetch-Mode", "navigate");
                client.DefaultRequestHeaders.Add("Sec-Fetch-Site", "cross-site");
                client.DefaultRequestHeaders.Add("Upgrade-Insecure-Requests", "1");
                string html = await client.GetStringAsync(url);
                // 去掉没用的部分
                html = Regex.Replace(html, "<script[^>]*>.*?</script>", " ", RegexOptions.Singleline | RegexOptions.IgnoreCase);
                html = Regex.Replace(html, "<style[^>]*>.*?</style>", " ", RegexOptions.Singleline | RegexOptions.IgnoreCase);
                html = Regex.Replace(html, "<!--.*?-->", " ", RegexOptions.Singleline);
                html = Regex.Replace(html, "<nav[^>]*>.*?</nav>", " ", RegexOptions.Singleline | RegexOptions.IgnoreCase);
                html = Regex.Replace(html, "<header[^>]*>.*?</header>", " ", RegexOptions.Singleline | RegexOptions.IgnoreCase);
                html = Regex.Replace(html, "<footer[^>]*>.*?</footer>", " ", RegexOptions.Singleline | RegexOptions.IgnoreCase);
                // 去标签
                string text = Regex.Replace(html, "<[^>]+>", " ");
                text = System.Net.WebUtility.HtmlDecode(text);
                text = Regex.Replace(text, "\\s+", " ").Trim();
                if (text.Length > maxChars) text = text.Substring(0, maxChars);
                return text;
            }
        }
        catch (Exception ex) { SumLog("抓正文失败: " + ex.Message); return ""; }
    }

    static string CleanHtml(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        s = Regex.Replace(s, "<[^>]+>", "");
        s = System.Net.WebUtility.HtmlDecode(s);
        s = Regex.Replace(s, "\\s+", " ").Trim();
        return s;
    }

    static object BuildTools()
    {
        var props = new Dictionary<string, object>();
        props["query"] = new Dictionary<string, object> { { "type", "string" }, { "description", "搜索关键词，简短，不要带问句" } };
        var pars = new Dictionary<string, object>();
        pars["type"] = "object";
        pars["properties"] = props;
        pars["required"] = new string[] { "query" };
        var fn = new Dictionary<string, object>();
        fn["name"] = "search_web";
        fn["description"] = "查你不知道的东西：人名、网络梗、新闻、产品、事件。不确定就先查，不要凭印象猜。";
        fn["parameters"] = pars;
        var tool = new Dictionary<string, object>();
        tool["type"] = "function";
        tool["function"] = fn;
        var list = new List<object>();
        list.Add(tool);
        return list;
    }

    static bool LooksLikeDontKnow(string s)
    {
        if (string.IsNullOrEmpty(s)) return false;
        string[] keys = new string[] { "不知道", "不了解", "没听说", "是什么", "不清楚", "不认识", "没听过", "不了解" };
        for (int i = 0; i < keys.Length; i++) if (s.Contains(keys[i])) return true;
        return false;
    }

    static async Task<string> ProbeToolCallAsync()
    {
        try
        {
            SumLog("ProbeToolCall: 进入");
            string first = await RequestWithTools("auto");
            if (first == "__TOOL__") return "";
            if (first == null) return null;
            SumLog("没调工具, 她的回答前30字: " + (first.Length > 30 ? first.Substring(0, 30) : first));
            if (LooksLikeDontKnow(first))
            {
                SumLog("她说不知道 → 软提示她去查");
                SetStatus("  她正在查手机…");
                HintSearch = true;
                string second = null;
                try
                {
                    second = await RequestWithTools("auto");
                }
                finally { HintSearch = false; }
                if (second == "__TOOL__") return "";
                if (second != null && second.Trim() != "" && !HasLoop(second) && second.Length < 300 && !LooksLikeDontKnow(second))
                {
                    SumLog("第二次回答可用，采用");
                    return second;
                }
                SumLog("第二次回答不可用，回退第一次");
                return first;
            }
            return first;
        }
        catch (Exception ex) { SumLog("Probe异常: " + ex.Message); return null; }
    }

    static async Task<string> RequestWithTools(string choice)
    {
        try
        {
            var payload = new Dictionary<string, object>();
            payload["messages"] = BuildMessages();
            payload["tools"] = BuildTools();
            payload["tool_choice"] = choice;
            payload["stream"] = false;
            payload["temperature"] = 0.8;
            payload["max_tokens"] = 400;
            string json = new JavaScriptSerializer().Serialize(payload);
            using (var client = new HttpClient())
            {
                client.Timeout = TimeSpan.FromSeconds(35);
                var req = new HttpRequestMessage(HttpMethod.Post, ModelUrl);
                req.Content = new StringContent(json, Encoding.UTF8, "application/json");
                var resp = await client.SendAsync(req);
                string body = await resp.Content.ReadAsStringAsync();
                var root = new JavaScriptSerializer().DeserializeObject(body) as Dictionary<string, object>;
                if (root != null)
                {
                    int pt = ExtractPromptTokens(body);
                    if (pt > 0) UpdateContextMeter(pt);
                }
                if (root == null || !root.ContainsKey("choices")) { SumLog("返回无 choices"); return null; }
                var choices = root["choices"] as object[];
                if (choices == null || choices.Length == 0) { SumLog("choices 空"); return null; }
                var c0 = choices[0] as Dictionary<string, object>;
                var msg = c0["message"] as Dictionary<string, object>;
                if (msg == null) { SumLog("message 空"); return null; }

                if (msg.ContainsKey("tool_calls") && msg["tool_calls"] != null)
                {
                    var tcs = msg["tool_calls"] as object[];
                    if (tcs != null && tcs.Length > 0)
                    {
                        var tc = tcs[0] as Dictionary<string, object>;
                        var fn = tc["function"] as Dictionary<string, object>;
                        if (fn != null && fn["name"].ToString() == "search_web")
                        {
                            string args = fn["arguments"].ToString();
                            var a = new JavaScriptSerializer().DeserializeObject(args) as Dictionary<string, object>;
                            string q = a != null && a.ContainsKey("query") ? a["query"].ToString() : "";
                            if (q.Trim() != "")
                            {
                                SumLog("工具调用: query=" + q);
                                string sq = BuildSearchQuery(q);
                                string r = await SearchWebAsync(sq);
                                SumLog("搜索词=" + sq + " 结果长度=" + (r == null ? 0 : r.Length));
                                if (IsRelevant(sq, r)) { WebResult = r; SumLog("判定相关，采用"); }
                                else SumLog("判定不相关，丢弃");
                                SetStatus(WebResult != "" ? "  查到了" : "  没查到");
                                return "__TOOL__";
                            }
                        }
                    }
                }
                return msg.ContainsKey("content") && msg["content"] != null ? msg["content"].ToString() : null;
            }
        }
        catch (Exception ex) { SumLog("RequestWithTools异常: " + ex.Message); return null; }
    }

    static bool LooksLikeCode(string s)
    {
        if (string.IsNullOrEmpty(s)) return false;
        string t = s.ToLowerInvariant();
        string[] keys = new string[] {
            "python", "import ", "def ", "class ", "print(", "argparse", "pip ", "npm ",
            "git ", "cmd", "powershell", "bash", "console.log", "function(", "var ", "let ",
            "#include", "sudo", "chmod", "--name", "hello_qwen", ".py", ".js", ".bat", ".exe",
            "```", "{", "}", "();", "==", "-> "
        };
        int hits = 0;
        for (int i = 0; i < keys.Length; i++)
        {
            if (t.Contains(keys[i])) hits++;
        }
        return hits >= 2;
    }

    static List<object> BuildMessages()
    {
        var list = new List<object>();
        string sys = BuildSystemPrompt();
        if (LooksLikeCode(LastUserText))
        {
            sys += "\n\n【注意】对方这次发的是代码或者命令行。你不会编程，看到这种东西就是一头雾水。"
                 + "你只能问「这什么」「一堆英文，看不懂」「你发这个干嘛」，语气可以有点不耐烦。"
                 + "绝对不许你解释代码含义、不许分析逻辑、不许预测或模拟运行结果、不许输出任何代码。";
        }
        string sums = LoadRecentSummaries(3);
        if (sums != "")
        {
            sys += "\n\n（你脑子里还留着一些印象，是你们之前那段时间的经过：\n" + sums + "）\n";
            sys += "这些是你自己记得的，不是资料。可以自然拿出来说。";
        }
        string samples = GetSamplesForPrompt();
        if (samples != "")
        {
            sys += "\n\n【你平时就是这么说的人，说话时参考这个感觉和语气，别照抄原句】\n" + samples;
        }
        if (HintSearch)
        {
            sys += "\n（这次对方问的事你是真不知道。别直接说不知道，先调用 search_web 查一下，查完再说。）";
        }
        if (WebResult != "")
        {
            sys += "\n\n（他刚问了个你不知道的事，你顺手用手机查了一下，查到这些：\n" + WebResult + "）\n";
            sys += "用你自己的语气说出来，就像你本来就知道一样。别念搜索结果、别说「根据查询」「我查到」这种话，也别把标题原样复述。";
            sys += "但是：如果上面只有网站名字、没有具体内容（比如只看到「今日头条」「央视网」这种），那你只说你看到几家新闻站，具体内容没细看——绝对不许自己补新闻。编出来的新闻一开口就露馅。\n";
        }
        else if (LastUserText != "" && IsNewsQuery(LastUserText))
        {
            sys += "\n\n（他问你最近有什么新闻、有什么热点。你不看新闻，对时事没兴趣，也说不清楚那些事。"
                 + "用你自己的语气说你不看新闻、让他讲给你听。绝对不许编任何新闻，编了一问细节就穿帮。）";
        }
        else if (LastUserText != "" && NeedsWebSearch(LastUserText))
        {
            sys += "\n\n（他刚问的事你也不懂，你查了一下，但没查到有用的。就照实说你没搞明白，别硬编。）";
        }
        if (CurrentRecall != "")
        {
            sys += "\n\n（你脑子里冒出一些旧事——都是你们之前一起经历过的，可能跟他现在说的有关，也可能没关系：\n" + CurrentRecall + "）\n";
            sys += "这些不是别人告诉你的，是你自己经历过的。你自己看哪条真对得上——对不上的别提，别硬往上套。对上了就自然说出来，带点你当时的反应，别像念清单、别原样复述。";
        }
        list.Add(new Dictionary<string, object> { { "role", "system" }, { "content", sys } });
        foreach (var m in History) list.Add(m);
        return list;
    }

    // ================= 聊天 =================
    // 进入"第一次见面"的全屏档案模式
    static void EnterGuide() { EnterGuide(false); }

    static void EnterGuide(bool firstTime)
    {
        try
        {
            InGuide = true;
            FirstTimeGuide = firstTime;
            SidePanel.Visibility = Visibility.Visible;
            RootGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
            RootGrid.ColumnDefinitions[1].Width = new GridLength(0);
            MainPanel.Visibility = Visibility.Collapsed;
            SidePanel.BorderThickness = new Thickness(0);
            SideScroll.HorizontalContentAlignment = HorizontalAlignment.Center;
            SideStack.Width = 680;
            SideStack.HorizontalAlignment = HorizontalAlignment.Center;
            SaveBtn.Visibility = Visibility.Collapsed;
            ClearBtn.Visibility = Visibility.Collapsed;
            GenSampleBtn.Visibility = Visibility.Collapsed;
            GuideBar.Visibility = Visibility.Visible;
            GuideClearBtn.Visibility = firstTime ? Visibility.Collapsed : Visibility.Visible;
            GuideStartBtn.Content = firstTime ? "开始" : "保存";
            BackBtn.Visibility = firstTime ? Visibility.Collapsed : Visibility.Visible;
            SideScroll.Padding = firstTime ? new Thickness(22, 20, 22, 20) : new Thickness(22, 62, 22, 20);
            if (PhoneText != null) PhoneText.Text = "地址：" + Web.Address + "\n密码：" + Web.Password;
            if (PhoneInfo != null) PhoneInfo.Visibility = firstTime ? Visibility.Collapsed : Visibility.Visible;
            SetStatus("  先告诉我她是谁");
        }
        catch { }
    }

    static void ExitGuide()
    {
        try
        {
            InGuide = false;
            RootGrid.ColumnDefinitions[0].Width = new GridLength(0);
            RootGrid.ColumnDefinitions[1].Width = new GridLength(1, GridUnitType.Star);
            SidePanel.Visibility = Visibility.Collapsed;
            MainPanel.Visibility = Visibility.Visible;
            SidePanel.BorderThickness = new Thickness(0, 0, 1, 0);
            SideScroll.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            SideStack.Width = double.NaN;
            SideStack.HorizontalAlignment = HorizontalAlignment.Stretch;
            SaveBtn.Content = "保存设定";
            SaveBtn.Visibility = Visibility.Visible;
            ClearBtn.Visibility = Visibility.Visible;
            GenSampleBtn.Visibility = Visibility.Visible;
            GuideBar.Visibility = Visibility.Collapsed;
            BackBtn.Visibility = Visibility.Collapsed;
            SideScroll.Padding = new Thickness(22, 20, 22, 20);
            SetStatus("");
        }
        catch { }
    }

    static async void Send()
    {
        string text = InputBox.Text.Trim();
        if (text == "") return;
        if (!Online)
        {
            StatusText.Text = "  还没连上，等一会儿";
            return;
        }
        InputBox.Text = "";
        SendBtn.IsEnabled = false;
        if (IsBusy) SetStatus("  她话还没说完，稍等…");
        // 气泡由 HandleTurn 在拿到话轮之后统一创建，两个页面同时发也不会错位
        await HandleTurn(text, true,
            delegate (string t) { },
            delegate (string finalText, string rawText) { },
            delegate (string err) { });
        SendBtn.IsEnabled = true;
    }

    // 一句话的完整处理：好感、检索记忆、调工具、流式生成、清洗、存档、修上下文。
    // 桌面窗口和网页都走这一个函数；界面相关的动作全交给调用方传进来的回调。
    // onStream：每多一片字调一次（参数是当前全文）
    // onFinal ：收尾（参数是清理后的最终文本、清理前的原始文本）
    // onError ：出错（参数是错误信息）
    // 同一时间只处理一句话：桌面和手机同时发，排队。
    static readonly System.Threading.SemaphoreSlim TurnGate = new System.Threading.SemaphoreSlim(1, 1);
    // 现在有没有人在说话（锁被占着）
    public static bool IsBusy { get { return TurnGate.CurrentCount == 0; } }

    static async Task HandleTurn(string text, bool mirrorToDesktop, Action<string> onStream, Action<string, string> onFinal, Action<string> onError)
    {
        if (string.IsNullOrEmpty(text)) return;
        if (!Online) { onError("还没连上"); return; }

        await TurnGate.WaitAsync();
        Action<string> stream = onStream;
        Action<string, string> fin = onFinal;
        Action<string> errHandler = onError;
        try
        {
            // 桌面显示：拿住话轮之后再建气泡。
            // 两个页面同时发消息时，谁在说话谁的气泡就在最后，不会互相写串。
            if (mirrorToDesktop)
            {
                string herName = GetHerName();
                OnUi(delegate
                {
                    if (Chat == null) return;
                    AddBubble("你", text, true);
                    AddBubble(herName, "", false);
                });
                stream = delegate (string t)
                {
                    OnUi(delegate { if (Chat != null) { Chat.UpdateLast(t); ScrollToBottom(); } });
                    onStream(t);
                };
                fin = delegate (string f, string r)
                {
                    OnUi(delegate { if (Chat != null) { Chat.UpdateLast(f); ScrollToBottom(); } });
                    onFinal(f, r);
                };
                errHandler = delegate (string e)
                {
                    OnUi(delegate { if (Chat != null) Chat.UpdateLast("（出错：" + e + "）"); });
                    onError(e);
                };
            }
            // 让模型判断这句话让她开心还是难过（不再靠词表硬算）
            int affDelta = await JudgeAffectionDelta(text);
            ApplyAffection(affDelta, text);
            CurrentRecall = await SearchMemoryAsync(text);
            LastUserText = text;
            WebResult = "";
            SaveTurn("user", text);
            History.Add(new Dictionary<string, object> { { "role", "user" }, { "content", text } });
            var sb = new StringBuilder();
            try
            {
                string direct = null;
                if (EnableToolCall && !IsNewsQuery(text))
                {
                    if (IsFactLookup(text) && !HintSearch)
                    {
                        // 明说是要查的事：先真去查一次，别让她张口就编
                        string q = BuildSearchQuery(text);
                        string r = await SearchWebAsync(q);
                        bool ok = IsRelevant(q, r);
                        if (ok) WebResult = r;
                        SumLog("主动搜索: " + q + " 长度=" + (r == null ? 0 : r.Length) + " 采用=" + ok
                            + " 开头=[" + (string.IsNullOrEmpty(r) ? "" : r.Substring(0, Math.Min(120, r.Length))) + "]");
                    }
                    else
                    {
                        direct = await ProbeToolCallAsync();
                    }
                }
                if (direct != null && direct.Trim() != "")
                {
                    string d = CleanSearchClaim(CleanReply(direct));
                    History.Add(new Dictionary<string, object> { { "role", "assistant" }, { "content", d } });
                    SaveTurn("assistant", d);
                    BuildIndexIfNeeded();
                    fin(d, d);
                }
                else
                {
                    await StreamFromModel(sb, stream);
                    string raw = sb.ToString();
                    string cleaned = CleanSearchClaim(CleanReply(raw));
                    // 一句话说了三遍这种事，当场重来一次（这次提示里会让她换开头）
                    if (IsRepeatOfRecent(cleaned))
                    {
                        SumLog("回复和最近重复，重新生成一次");
                        sb.Clear();
                        try { await StreamFromModel(sb, stream); } catch { }
                        if (sb.Length > 0) cleaned = CleanSearchClaim(CleanReply(sb.ToString()));
                    }
                    History.Add(new Dictionary<string, object> { { "role", "assistant" }, { "content", cleaned } });
                    SaveTurn("assistant", cleaned);
                    BuildIndexIfNeeded();
                    fin(cleaned, raw);
                }
                if (History.Count > ContextTurns)
                {
                    History.RemoveRange(0, History.Count - ContextTurns);
                }
            }
            catch (Exception ex)
            {
                SumLog("对话出错: " + ex.ToString());
                errHandler(ex.Message);
            }
        }
        finally { TurnGate.Release(); }
    }

    static async Task StreamFromModel(StringBuilder sb, Action<string> onUpdate)
    {
        var payload = new Dictionary<string, object>();
        payload["messages"] = BuildMessages();
        payload["stream"] = true;
        payload["temperature"] = 0.85;
        payload["max_tokens"] = 500;
        payload["stream_options"] = new Dictionary<string, object> { { "include_usage", true } };
        string json = new JavaScriptSerializer().Serialize(payload);

        using (var client = new HttpClient())
        {
            client.Timeout = TimeSpan.FromMinutes(5);
            var req = new HttpRequestMessage(HttpMethod.Post, ModelUrl);
            req.Content = new StringContent(json, Encoding.UTF8, "application/json");
            using (var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead))
            {
                if (!resp.IsSuccessStatusCode) throw new Exception("模型返回状态 " + (int)resp.StatusCode);
                using (var stream = await resp.Content.ReadAsStreamAsync())
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    string line;
                    while ((line = await reader.ReadLineAsync()) != null)
                    {
                        if (!line.StartsWith("data:")) continue;
                        string data = line.Substring(5).Trim();
                        if (data == "[DONE]") break;
                        int pt = ExtractPromptTokens(data);
                        if (pt > 0) UpdateContextMeter(pt);
                        string delta = ExtractDelta(data);
                        if (!string.IsNullOrEmpty(delta))
                        {
                            sb.Append(delta);
                            if (HasLoop(sb.ToString()))
                            {
                                SumLog("检测到复读，强制中止");
                                break;
                            }
                            onUpdate(sb.ToString());
                        }
                    }
                }
            }
        }
    }

    static int ExtractPromptTokens(string json)
    {
        try
        {
            var root = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>;
            if (root == null || !root.ContainsKey("usage")) return 0;
            var u = root["usage"] as Dictionary<string, object>;
            if (u == null || !u.ContainsKey("prompt_tokens")) return 0;
            return Convert.ToInt32(u["prompt_tokens"]);
        }
        catch { return 0; }
    }

    static async Task<string> VectorSearchAsync(string query)
    {
        try
        {
            if (!File.Exists(VectorFile)) return "";
            if (!IsEmbedOnline()) return "";
            List<double> qv = await EmbedText(query);
            if (qv == null) return "";
            string[] vlines = File.ReadAllLines(VectorFile);
            var scored = new List<object[]>();
            for (int i = 0; i < vlines.Length; i++)
            {
                var d = ParseLine(vlines[i]);
                if (d == null || !d.ContainsKey("vec")) continue;
                var raw = d["vec"] as object[];
                if (raw == null) continue;
                double dot = 0, na = 0, nb = 0;
                int n = Math.Min(qv.Count, raw.Length);
                for (int k = 0; k < n; k++)
                {
                    double b = Convert.ToDouble(raw[k]);
                    dot += qv[k] * b;
                    na += qv[k] * qv[k];
                    nb += b * b;
                }
                double sim = dot / (Math.Sqrt(na) * Math.Sqrt(nb) + 1e-9);
                if (sim > 0.5) scored.Add(new object[] { Convert.ToInt32(d["line"]), sim });
            }
            scored.Sort(delegate (object[] a, object[] b) { return ((double)b[1]).CompareTo((double)a[1]); });
            string[] lines = File.ReadAllLines(MemoryFile);
            var sb = new StringBuilder();
            for (int i = 0; i < scored.Count && i < 5; i++)
            {
                int idx = (int)scored[i][0];
                if (idx < 0 || idx >= lines.Length) continue;
                var d = ParseLine(lines[idx]);
                if (d == null) continue;
                string who = d["role"].ToString() == "user" ? "他说过" : "你说过";
                string rel = RelativeTime(d["t"].ToString());
                sb.Append("- " + who + "：「" + d["content"].ToString() + "」" + (rel != "" ? "（" + rel + "）" : "") + "\n");
            }
            if (sb.Length > 0) SumLog("向量检索: 命中 " + Math.Min(scored.Count, 3) + " 条");
            return sb.ToString();
        }
        catch { return ""; }
    }

    static async Task<string> SearchMemoryAsync(string query)
    {
        string kw = SearchMemory(query);
        string vec = await VectorSearchAsync(query);
        if (vec == "") return kw;
        if (kw == "") return vec;
        return kw + vec;
    }

    static int EstimateHistoryTokens()
    {
        int chars = 0;
        for (int i = 0; i < History.Count; i++)
        {
            var d = History[i] as Dictionary<string, object>;
            if (d != null && d.ContainsKey("content") && d["content"] != null) chars += d["content"].ToString().Length;
        }
        return (int)(chars * 1.5) + 3000;
    }

    static void TrimHistoryIfNeeded(int promptTokens)
    {
        try
        {
            int CTX = CtxSize;
            int trigger = (int)(CTX * 0.70);
            int target = (int)(CTX * 0.25);
            int hardCap = (int)(CTX * 0.90);
            if (promptTokens < trigger) return;
            int before = History.Count;
            int guard = 0;
            while (guard < 2000)
            {
                // 绝对下限：留 2 轮，再少就不像聊天了
                if (History.Count <= 4) break;
                // 已经降到目标以下，收手
                if (EstimateHistoryTokens() <= target) break;
                // 保留了 6 轮以上、且没到爆仓线，收手
                if (History.Count <= 12 && EstimateHistoryTokens() <= hardCap) break;
                History.RemoveAt(0);
                if (History.Count > 0)
                {
                    var d = History[0] as Dictionary<string, object>;
                    if (d != null && d["role"].ToString() == "assistant") History.RemoveAt(0);
                }
                guard++;
            }
            SumLog("上下文清理: " + before + " 条 → " + History.Count + " 条 (触发 token=" + promptTokens + ")");
        }
        catch (Exception ex) { SumLog("清理异常: " + ex.Message); }
    }

    static void UpdateContextMeter(int promptTokens)
    {
        try
        {
            TrimHistoryIfNeeded(promptTokens);
            if (CtxText == null) return;
            double pct = promptTokens * 100.0 / CtxSize;
            string text = "  上下文 " + (promptTokens / 1000.0).ToString("0.0") + "K / " + (CtxSize / 1024) + "K";
            string color = pct > 90 ? "#E05C5C" : (pct > 70 ? "#D9A441" : "#6E7681");
            if (CtxText.Dispatcher.CheckAccess())
            {
                CtxText.Text = text;
                CtxText.Foreground = (Brush)new BrushConverter().ConvertFromString(color);
            }
            else
            {
                CtxText.Dispatcher.BeginInvoke(new Action(delegate
                {
                    try
                    {
                        CtxText.Text = text;
                        CtxText.Foreground = (Brush)new BrushConverter().ConvertFromString(color);
                    }
                    catch { }
                }));
            }
        }
        catch { }
    }

    static string CleanSearchClaim(string s)
    {
        if (string.IsNullOrEmpty(s)) return s;
        string[] claims = new string[] { "搜了一下，", "搜了一下,", "我搜了一下，", "我搜了一下,",
                                         "查了一下，", "查了一下,", "我查了一下，", "我查了一下,",
                                         "根据搜索，", "根据搜索,", "搜索了一下，", "搜索了一下,",
                                         "我去查了，", "我查了查，",
                                         "小咪查一下，", "小咪查一下。", "小咪查一下，", "小咪查一下",
                                         "我查一下，", "我查一下。", "让我查一下，", "让我查一下。", "让我查一下",
                                         "（过了一会儿）", "(过了一会儿)" };
        for (int i = 0; i < claims.Length; i++) s = s.Replace(claims[i], "");
        // 删完可能留下别扭的标点
        s = s.Replace("好的，。", "好的。").Replace("，，", "，").Replace("。。", "。").Replace("，。", "。").Replace("。，", "。");
        return s.Trim();
    }

    static bool HasLoop(string s)
    {
        if (s == null || s.Length < 80) return false;
        string tail = s.Substring(s.Length - 30);
        if (tail.Trim() == "") return false;
        int count = 0, i = 0;
        while ((i = s.IndexOf(tail, i, StringComparison.Ordinal)) >= 0)
        {
            count++;
            i += 1;
            if (count >= 3) return true;
        }
        return false;
    }

    static string ExtractDelta(string json)
    {
        try
        {
            var root = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>;
            if (root == null || !root.ContainsKey("choices")) return null;
            var choices = root["choices"] as object[];
            if (choices == null || choices.Length == 0) return null;
            var c0 = choices[0] as Dictionary<string, object>;
            if (c0 == null || !c0.ContainsKey("delta")) return null;
            var delta = c0["delta"] as Dictionary<string, object>;
            if (delta == null || !delta.ContainsKey("content")) return null;
            return delta["content"] as string;
        }
        catch { return null; }
    }

    static void SaveAffectionNow()
    {
        try { File.WriteAllText(AffFile, Affection.ToString(), new UTF8Encoding(false)); }
        catch { }
    }

    static void LoadAffection()
    {
        try
        {
            if (!File.Exists(AffFile)) return;
            int v = 0;
            if (int.TryParse(File.ReadAllText(AffFile).Trim(), out v)) Affection = Math.Max(0, Math.Min(500, v));
            if (AffText != null) AffText.Text = "  好感 " + Affection;
        }
        catch { }
    }


    static bool IsMeaningful(string s)
    {
        int cn = 0;
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] >= 0x4E00 && s[i] <= 0x9FFF) cn++;
        }
        return cn >= 2;
    }

    // 让模型自己判断：这句话让她开心还是难过。返回值 -2 到 +2
    static async Task<int> JudgeAffectionDelta(string userText)
    {
        try
        {

            var msgs = new List<object>();
            msgs.Add(new Dictionary<string, object> { { "role", "system" }, { "content",
                "你是一个情感判断器。根据最近的对话气氛，判断下面这句话会让「她」开心还是难过。\n"
                + "她的性格：" + UiText(PersonBox).Trim() + "\n"
                + "判分标准（只输出一个数字，不要解释）：\n"
                + "2 = 明确表达喜欢、感谢、夸奖、关心\n"
                + "1 = 友善、客气、温和、撒娇、打情骂俏\n"
                + "0 = 普通聊天、家常、说事、转移话题、什么也没表达\n"
                + "-1 = 冷淡、敷衍、不耐烦\n"
                + "-2 = 只有明显的骂人、羞辱、威胁、恶意才算\n"
                + "注意：要看气氛。两人在调情、打闹的时候，「小笨蛋」「傻瓜」这类是撒娇不是骂人；两个人正在吵架、他语气凶的时候，同样的词才是侮辱。" } });
            // 带上最近几轮对话，让判断器知道现在是什么气氛
            for (int i = Math.Max(0, History.Count - 4); i < History.Count; i++)
            {
                var hd = History[i] as Dictionary<string, object>;
                if (hd == null || !hd.ContainsKey("role") || !hd.ContainsKey("content")) continue;
                msgs.Add(new Dictionary<string, object> {
                    { "role", hd["role"].ToString() },
                    { "content", hd["content"].ToString() } });
            }
            msgs.Add(new Dictionary<string, object> { { "role", "user" }, { "content", "对方说：" + userText } });
            var payload = new Dictionary<string, object>();
            payload["messages"] = msgs;
            payload["stream"] = false;
            payload["max_tokens"] = 8;
            payload["temperature"] = 0;
            string json = new JavaScriptSerializer().Serialize(payload);
            using (var client = new HttpClient())
            {
                client.Timeout = TimeSpan.FromSeconds(20);
                var req = new HttpRequestMessage(HttpMethod.Post, ModelUrl);
                req.Content = new StringContent(json, Encoding.UTF8, "application/json");
                var resp = await client.SendAsync(req);
                string body = await resp.Content.ReadAsStringAsync();
                var root = new JavaScriptSerializer().DeserializeObject(body) as Dictionary<string, object>;
                if (root == null || !root.ContainsKey("choices")) return 0;
                var choices = root["choices"] as object[];
                if (choices == null || choices.Length == 0) return 0;
                var c0 = choices[0] as Dictionary<string, object>;
                var msg = c0["message"] as Dictionary<string, object>;
                if (msg == null || msg["content"] == null) return 0;
                Match m = Regex.Match(msg["content"].ToString(), "-?\\d");
                if (!m.Success) return 0;
                int v;
                if (int.TryParse(m.Value, out v))
                {
                    if (v > 2) v = 2;
                    if (v < -2) v = -2;
                    return v;
                }
            }
        }
        catch (Exception ex) { SumLog("好感判断失败: " + ex.Message); }
        return 0;
    }

    static int RudeStreak = 0;
    static readonly Random AffRnd = new Random();
    // 最近几轮他对她说话的情感（-2..2），用来让她记得"刚被凶过"
    static readonly List<int> RecentMoods = new List<int>();
    static DateTime LastTalkTime = DateTime.MinValue;
    // 成人内容是否解锁：带滞回的开关，避免在临界值反复横跳
    // 好感 >= 420 开，< 380 关，中间保持原状
    static bool AdultUnlocked = false;

    static string UnlockFile { get { return Path.Combine(AppDir, "unlocked.txt"); } }

    static void LoadAdultUnlock()
    {
        try
        {
            if (File.Exists(UnlockFile))
            {
                AdultUnlocked = File.ReadAllText(UnlockFile).Trim() == "1";
                return;
            }
        }
        catch { }
        // 没有标记文件（第一次）：按好感判断
        AdultUnlocked = Affection >= 400;
    }

    static void SaveAdultUnlock()
    {
        try { File.WriteAllText(UnlockFile, AdultUnlocked ? "1" : "0", new UTF8Encoding(false)); } catch { }
    }

    static void UpdateAdultUnlock()
    {
        bool old = AdultUnlocked;
        if (Affection >= 420) AdultUnlocked = true;
        else if (Affection < 380) AdultUnlocked = false;
        if (old != AdultUnlocked) SaveAdultUnlock();
    }

    static void ApplyAffection(int delta, string userText)
    {
        int rawMood = delta;  // 模型原始判断（-2..2），后面用来记情绪
        int before = Affection;
        if (delta > 0)
        {
            // 只有明确道歉才降连击。光来要抱、说好话不算——他骂完就想要抱，没门
            bool apologize = userText.Contains("对不起") || userText.Contains("我错了")
                          || userText.Contains("抱歉") || userText.Contains("是我不对")
                          || userText.Contains("不该那么说") || userText.Contains("我道歉");
            if (apologize && RudeStreak > 0) RudeStreak--;
            // 边际效应，越接近满格（500）越难涨
            int chance = (500 - Affection) / 5;
            if (chance > 0 && AffRnd.Next(100) < chance) Affection = Math.Min(500, Affection + 1);
        }
        else if (delta <= -2)
        {
            // 骂人：连击指数级，3 的 n 次方，不设上限（3、9、27、81、243、729…）
            RudeStreak++;
            double p = Math.Pow(3, RudeStreak);
            int loss = p > 500 ? 500 : (int)p;
            Affection = Math.Max(0, Affection - loss);
        }
        else
        {
            // 中性、冷淡：不打断连击，连击保留
        }
        delta = Affection - before;
        // 记下这轮的情绪，让她后面记得"刚被凶过"
        RecentMoods.Add(rawMood);
        if (RecentMoods.Count > 5) RecentMoods.RemoveAt(0);
        LastTalkTime = DateTime.Now;
        UpdateAdultUnlock();
        SetAffText();
        SaveAffectionNow();
        try { File.AppendAllText(Path.Combine(AppDir, "affection.log"), DateTime.Now.ToString("HH:mm:ss") + "  " + before + " -> " + Affection + "  (" + (delta >= 0 ? "+" : "") + delta + ")  [" + userText + "]\r\n", new UTF8Encoding(false)); }
        catch { }
    }

    static void UpdateAffection(string userText)
    {
        int before = Affection;
        if (IsMeaningful(userText)) Affection = Math.Min(500, Affection + 1);
        string[] rude = new string[] { "上床", "睡你", "脱衣", "裸", "操", "傻逼", "滚", "贱",
                                       "砍死", "杀了", "打死", "尸体", "强奸", "变态", "血腥", "揍" };
        for (int i = 0; i < rude.Length; i++)
        {
            if (userText.Contains(rude[i])) { Affection = Math.Max(0, Affection - 5); break; }
        }
        string[] warm = new string[] { "喜欢你", "谢谢", "晚安", "想你", "辛苦了", "对不起" };
        for (int i = 0; i < warm.Length; i++)
        {
            if (userText.Contains(warm[i])) { Affection = Math.Min(500, Affection + 2); break; }
        }
        SetAffText();
        SaveAffectionNow();
        try { File.AppendAllText(Path.Combine(AppDir, "affection.log"), DateTime.Now.ToString("HH:mm:ss") + "  " + before + " -> " + Affection + "  [" + userText + "]\r\n", new UTF8Encoding(false)); }
        catch { }
    }

    // 好感数字更新到界面。桌面线程直接改，别的线程丢回界面线程改。
    static void SetAffText()
    {
        try
        {
            if (AffText == null) return;
            if (AffText.Dispatcher.CheckAccess()) AffText.Text = "  好感 " + Affection;
            else AffText.Dispatcher.BeginInvoke(new Action(delegate { AffText.Text = "  好感 " + Affection; }));
        }
        catch { }
    }

    // 状态栏文字更新。网页在后台线程发消息时也会调到这里。
    static void SetStatus(string text)
    {
        try
        {
            if (StatusText == null) return;
            if (StatusText.Dispatcher.CheckAccess()) StatusText.Text = text;
            else StatusText.Dispatcher.BeginInvoke(new Action(delegate { StatusText.Text = text; }));
        }
        catch { }
    }

    // 读设定框的文字。桌面线程直接读；网页在后台线程时，借界面线程读一下（很短）。
    static string UiText(TextBox tb)
    {
        if (tb == null) return "";
        try
        {
            if (tb.Dispatcher.CheckAccess()) return tb.Text;
            string s = "";
            tb.Dispatcher.Invoke(new Action(delegate { s = tb.Text; }));
            return s;
        }
        catch { return ""; }
    }

    // 她的名字，没填就叫"她"
    static string GetHerName()
    {
        string s = UiText(NameBox).Trim();
        return s == "" ? "她" : s;
    }

    // 把一段界面操作丢回界面线程执行。桌面线程直接跑，别的线程排队。
    static void OnUi(Action a)
    {
        try
        {
            if (Win == null) return;
            if (Win.Dispatcher.CheckAccess()) a();
            else Win.Dispatcher.BeginInvoke(a);
        }
        catch { }
    }

    static void ScrollToBottom()
    {
        try { if (Chat != null) Chat.ScrollToEnd(); }
        catch { }
    }

    static T FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        try
        {
            int n = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < n; i++)
            {
                DependencyObject child = VisualTreeHelper.GetChild(parent, i);
                if (child is T) return (T)child;
                T r = FindChild<T>(child);
                if (r != null) return r;
            }
        }
        catch { }
        return null;
    }

    static void AddBubble(string who, string text, bool isUser)
    {
        try
        {
            if (Chat == null) return;
            Chat.Add(text, isUser);
        }
        catch { }
    }
}
