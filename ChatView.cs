using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

/// <summary>
/// 自绘聊天区：气泡跟着文字长，能滚动。
/// 选区功能留给第二步。
/// </summary>
public class ChatView : FrameworkElement
{
    public class ChatMsg
    {
        public string Text;
        public bool IsUser;
        public FormattedText Ft;
        public double X, Y, W, H;
    }

    readonly List<ChatMsg> _msgs = new List<ChatMsg>();
    double _scroll = 0;
    double _totalH = 0;

    // 选区（消息级）
    int _selFrom = -1;
    int _selTo = -1;
    bool _dragging = false;

    static readonly Brush SelBrush = Freeze(new SolidColorBrush(Color.FromArgb(70, 0x6C, 0xA8, 0xFF)));

    static readonly Typeface Face = new Typeface(new FontFamily("Microsoft YaHei UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    static readonly Typeface FaceBold = new Typeface(new FontFamily("Microsoft YaHei UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    static readonly Brush BgBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x18, 0x1B, 0x20)));
    static readonly Brush UserBubble = Freeze(new SolidColorBrush(Color.FromRgb(0x3A, 0x6E, 0xA5)));
    static readonly Brush HerBubble = Freeze(new SolidColorBrush(Color.FromRgb(0x26, 0x2B, 0x33)));
    static readonly Brush UserText = Freeze(new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF)));
    static readonly Brush HerText = Freeze(new SolidColorBrush(Color.FromRgb(0xE6, 0xE9, 0xEE)));

    static Brush Freeze(Brush b) { b.Freeze(); return b; }

    public ChatView()
    {
        ClipToBounds = true;
        Focusable = true;
        AddHandler(MouseWheelEvent, new MouseWheelEventHandler(OnWheel), true);
        MouseLeftButtonDown += OnDown;
        MouseMove += OnMove;
        MouseLeftButtonUp += OnUp;
        KeyDown += OnKey;
    }

    int MsgAt(double y)
    {
        double cy = y + _scroll;
        for (int i = 0; i < _msgs.Count; i++)
        {
            var m = _msgs[i];
            if (cy >= m.Y && cy <= m.Y + m.H) return i;
        }
        // 落在空隙：找最近的一条
        int best = -1;
        double bestD = double.MaxValue;
        for (int i = 0; i < _msgs.Count; i++)
        {
            var m = _msgs[i];
            double d = Math.Min(Math.Abs(cy - m.Y), Math.Abs(cy - (m.Y + m.H)));
            if (d < bestD) { bestD = d; best = i; }
        }
        return best;
    }

    void OnDown(object sender, MouseButtonEventArgs e)
    {
        Focus();
        int idx = MsgAt(e.GetPosition(this).Y);
        if (idx >= 0)
        {
            _selFrom = idx;
            _selTo = idx;
            _dragging = true;
            CaptureMouse();
            InvalidateVisual();
        }
    }

    void OnMove(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        int idx = MsgAt(e.GetPosition(this).Y);
        if (idx >= 0)
        {
            _selTo = idx;
            InvalidateVisual();
        }
    }

    void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (_dragging)
        {
            _dragging = false;
            ReleaseMouseCapture();
        }
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.C && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            string t = GetSelectedText();
            if (t != "")
            {
                try { Clipboard.SetText(t); } catch { }
                e.Handled = true;
            }
        }
        else if (e.Key == Key.Escape)
        {
            _selFrom = -1; _selTo = -1;
            InvalidateVisual();
        }
    }

    public string GetSelectedText()
    {
        if (_selFrom < 0 || _selTo < 0) return "";
        int a = Math.Min(_selFrom, _selTo);
        int b = Math.Max(_selFrom, _selTo);
        var sb = new System.Text.StringBuilder();
        for (int i = a; i <= b && i < _msgs.Count; i++)
        {
            var m = _msgs[i];
            sb.Append(m.IsUser ? "我：" : "她：");
            sb.AppendLine(m.Text);
        }
        return sb.ToString();
    }

    public void ClearSelection()
    {
        _selFrom = -1; _selTo = -1;
        InvalidateVisual();
    }

    public int Count { get { return _msgs.Count; } }

    public void ClearAll()
    {
        _msgs.Clear();
        _scroll = 0;
        Invalidate();
    }

    public void Add(string text, bool isUser)
    {
        _msgs.Add(new ChatMsg { Text = text ?? "", IsUser = isUser });
        InvalidateMeasure();
        InvalidateVisual();
        Dispatcher.BeginInvoke(new Action(ScrollToEnd), System.Windows.Threading.DispatcherPriority.Background);
    }

    public void UpdateLast(string text)
    {
        if (_msgs.Count == 0) return;
        _msgs[_msgs.Count - 1].Text = text ?? "";
        InvalidateMeasure();
        InvalidateVisual();
        Dispatcher.BeginInvoke(new Action(ScrollToEnd), System.Windows.Threading.DispatcherPriority.Background);
    }

    public void ScrollToEnd()
    {
        _scroll = Math.Max(0, _totalH - ActualHeight);
        InvalidateVisual();
    }

    void Invalidate()
    {
        InvalidateMeasure();
        InvalidateVisual();
    }

    void OnWheel(object sender, MouseWheelEventArgs e)
    {
        double max = Math.Max(0, _totalH - ActualHeight);
        _scroll = Math.Max(0, Math.Min(max, _scroll - e.Delta));
        InvalidateVisual();
        e.Handled = true;
    }

    FormattedText Make(string text, bool isUser, double maxW)
    {
        var ft = new FormattedText(
            text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            Face,
            14,
            isUser ? UserText : HerText,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
        ft.MaxTextWidth = Math.Max(60, maxW);
        ft.LineHeight = 21;
        return ft;
    }

    protected override Size MeasureOverride(Size avail)
    {
        double areaW = double.IsInfinity(avail.Width) ? Math.Max(300, ActualWidth) : avail.Width;
        if (areaW < 50) areaW = 800;
        // 气泡最多占宽度的一半（像微信那样）
        double bubbleMax = Math.Max(140, areaW * 0.5);

        double y = 12;
        for (int i = 0; i < _msgs.Count; i++)
        {
            var m = _msgs[i];
            m.Ft = Make(m.Text, m.IsUser, bubbleMax - 26);
            m.W = Math.Min(bubbleMax, m.Ft.Width + 26);
            m.H = m.Ft.Height + 18;
            m.X = m.IsUser ? (areaW - m.W - 12) : 12;
            m.Y = y;
            y += m.H + 10;
        }
        _totalH = y;
        double h = double.IsInfinity(avail.Height) ? 400 : avail.Height;
        return new Size(areaW, h);
    }

    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(BgBrush, null, new Rect(0, 0, ActualWidth, ActualHeight));
        double max = Math.Max(0, _totalH - ActualHeight);
        if (_scroll > max) _scroll = max;
        if (_scroll < 0) _scroll = 0;

        dc.PushTransform(new TranslateTransform(0, -_scroll));
        for (int i = 0; i < _msgs.Count; i++)
        {
            var m = _msgs[i];
            if (m.Ft == null) continue;
            if (m.Y - _scroll > ActualHeight + 50) break;
            if (m.Y + m.H - _scroll < -50) continue;

            var rect = new Rect(m.X, m.Y, m.W, m.H);
            dc.DrawRoundedRectangle(m.IsUser ? UserBubble : HerBubble, null, rect, 12, 12);
            // 选中高亮
            if (_selFrom >= 0 && _selTo >= 0)
            {
                int a = Math.Min(_selFrom, _selTo);
                int b = Math.Max(_selFrom, _selTo);
                if (i >= a && i <= b)
                {
                    dc.DrawRoundedRectangle(SelBrush, null, rect, 12, 12);
                }
            }
            dc.DrawText(m.Ft, new Point(m.X + 13, m.Y + 8));
        }
        dc.Pop();
    }
}
