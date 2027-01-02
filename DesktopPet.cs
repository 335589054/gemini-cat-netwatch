using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using GeminiNetWatch;
using Microsoft.Win32;
using WfScreen = System.Windows.Forms.Screen;

namespace GeminiNetWatchPet
{
    public enum PetEdgeState
    {
        None = 0,
        Left = 1,
        Right = 2,
        Top = 3,
        Bottom = 4
    }

    internal static class PetWin32
    {
        public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
        public static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);
        public const uint SWP_NOSIZE = 0x0001;
        public const uint SWP_NOMOVE = 0x0002;
        public const uint SWP_NOACTIVATE = 0x0010;
        public const int GWL_EXSTYLE = -20;
        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_NOACTIVATE = 0x08000000;

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        public static void ApplyToolWindowStyle(Window win, bool noActivate)
        {
            try
            {
                var helper = new WindowInteropHelper(win);
                if (helper.Handle == IntPtr.Zero) return;
                int ex = GetWindowLong(helper.Handle, GWL_EXSTYLE);
                ex |= WS_EX_TOOLWINDOW;
                if (noActivate) ex |= WS_EX_NOACTIVATE;
                SetWindowLong(helper.Handle, GWL_EXSTYLE, ex);
            }
            catch { }
        }

        public static void EnforceTopmost(Window win, bool topmost)
        {
            try
            {
                var helper = new WindowInteropHelper(win);
                if (helper.Handle == IntPtr.Zero) return;
                SetWindowPos(helper.Handle, topmost ? HWND_TOPMOST : HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
            }
            catch { }
        }
    }

    /// <summary>
    /// Zero-dependency procedural WAV synthesizer for cat hissing, cute meows, and alert chimes.
    /// </summary>
    internal static class PetSoundEngine
    {
        private static readonly byte[] HissAlertWav;
        private static readonly byte[] WarningChimeWav;
        private static readonly byte[] RecoveryChimeWav;
        private static readonly byte[] PetMeowWav;
        private static readonly object PlayLock = new object();

        static PetSoundEngine()
        {
            HissAlertWav = BuildHissAlertWav();
            WarningChimeWav = BuildWarningChimeWav();
            RecoveryChimeWav = BuildRecoveryChimeWav();
            PetMeowWav = BuildPetMeowWav();
        }

        public static void PlayHissAlert() { PlayAsync(HissAlertWav); }
        public static void PlayWarning() { PlayAsync(WarningChimeWav); }
        public static void PlayRecovery() { PlayAsync(RecoveryChimeWav); }
        public static void PlayPetMeow() { PlayAsync(PetMeowWav); }

        private static void PlayAsync(byte[] wavData)
        {
            if (wavData == null || wavData.Length == 0) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                lock (PlayLock)
                {
                    try
                    {
                        using (var ms = new MemoryStream(wavData))
                        using (var player = new SoundPlayer(ms))
                        {
                            player.PlaySync();
                        }
                    }
                    catch { }
                }
            });
        }

        private static byte[] EncodePcm16Wav(short[] samples, int sampleRate)
        {
            int dataLen = samples.Length * 2;
            using (var ms = new MemoryStream(44 + dataLen))
            using (var bw = new BinaryWriter(ms))
            {
                bw.Write(new char[] { 'R', 'I', 'F', 'F' });
                bw.Write(36 + dataLen);
                bw.Write(new char[] { 'W', 'A', 'V', 'E' });
                bw.Write(new char[] { 'f', 'm', 't', ' ' });
                bw.Write(16);
                bw.Write((short)1); // PCM
                bw.Write((short)1); // Mono
                bw.Write(sampleRate);
                bw.Write(sampleRate * 2);
                bw.Write((short)2);
                bw.Write((short)16);
                bw.Write(new char[] { 'd', 'a', 't', 'a' });
                bw.Write(dataLen);
                for (int i = 0; i < samples.Length; i++)
                {
                    bw.Write(samples[i]);
                }
                return ms.ToArray();
            }
        }

        // Synthesizes a fierce airy cat "HISS!" layered with a crisp two-pulse alert chime
        private static byte[] BuildHissAlertWav()
        {
            const int sr = 22050;
            int total = (int)(sr * 0.72);
            short[] s = new short[total];
            var rng = new Random(1337);

            // Band-pass state variables for shaped feline hiss (~3.5kHz - 6.5kHz)
            double lp1 = 0, lp2 = 0, hpPrevX = 0, hpPrevY = 0;
            double phaseChirp = 0;

            for (int i = 0; i < total; i++)
            {
                double t = (double)i / sr;
                double sample = 0;

                // 1) Airy cat hiss burst (0.00s -> 0.48s)
                if (t < 0.48)
                {
                    double white = rng.NextDouble() * 2.0 - 1.0;
                    // High-pass ~2200Hz
                    double hp = 0.72 * (hpPrevY + white - hpPrevX);
                    hpPrevX = white;
                    hpPrevY = hp;
                    // Gentle low-pass ~7000Hz to shape sibilance
                    lp1 += 0.55 * (hp - lp1);
                    lp2 += 0.45 * (lp1 - lp2);

                    // Envelope: sharp puff attack + airy sibilant decay with subtle flutter
                    double env = (t < 0.035) ? (t / 0.035) : Math.Exp(-(t - 0.035) * 6.2);
                    double flutter = 0.85 + 0.15 * Math.Sin(2.0 * Math.PI * 34.0 * t);
                    sample += lp2 * env * flutter * 0.72;

                    // Brief fierce feline spit formant at very start (0.00 -> 0.09s)
                    if (t < 0.09)
                    {
                        double f = 1450.0 - t * 5500.0;
                        phaseChirp += 2.0 * Math.PI * Math.Max(400.0, f) / sr;
                        double spitEnv = Math.Sin(Math.PI * (t / 0.09));
                        sample += Math.Sin(phaseChirp) * spitEnv * 0.16;
                    }
                }

                // 2) Crisp urgent alert bell pulses (0.20s & 0.38s) so notification is unmistakable
                if (t >= 0.18 && t < 0.36)
                {
                    double dt = t - 0.18;
                    double env = Math.Min(1.0, dt / 0.008) * Math.Exp(-dt * 14.0);
                    sample += (Math.Sin(2.0 * Math.PI * 987.77 * dt) * 0.30 + Math.Sin(2.0 * Math.PI * 1975.5 * dt) * 0.10) * env;
                }
                if (t >= 0.34 && t < 0.68)
                {
                    double dt = t - 0.34;
                    double env = Math.Min(1.0, dt / 0.008) * Math.Exp(-dt * 9.5);
                    sample += (Math.Sin(2.0 * Math.PI * 739.99 * dt) * 0.32 + Math.Sin(2.0 * Math.PI * 1480.0 * dt) * 0.11) * env;
                }

                if (sample > 0.95) sample = 0.95;
                if (sample < -0.95) sample = -0.95;
                s[i] = (short)(sample * 29000);
            }
            return EncodePcm16Wav(s, sr);
        }

        private static byte[] BuildWarningChimeWav()
        {
            const int sr = 22050;
            int total = (int)(sr * 0.45);
            short[] s = new short[total];
            for (int i = 0; i < total; i++)
            {
                double t = (double)i / sr;
                double val = 0;
                if (t < 0.22)
                {
                    double env = Math.Min(1.0, t / 0.01) * Math.Exp(-t * 14.0);
                    val += (Math.Sin(2.0 * Math.PI * 783.99 * t) * 0.35 + Math.Sin(2.0 * Math.PI * 1567.98 * t) * 0.10) * env;
                }
                if (t >= 0.14)
                {
                    double dt = t - 0.14;
                    double env = Math.Min(1.0, dt / 0.01) * Math.Exp(-dt * 10.0);
                    val += (Math.Sin(2.0 * Math.PI * 1046.5 * dt) * 0.35 + Math.Sin(2.0 * Math.PI * 2093.0 * dt) * 0.08) * env;
                }
                s[i] = (short)(Math.Max(-0.95, Math.Min(0.95, val)) * 28000);
            }
            return EncodePcm16Wav(s, sr);
        }

        private static byte[] BuildRecoveryChimeWav()
        {
            const int sr = 22050;
            int total = (int)(sr * 0.62);
            short[] s = new short[total];
            double[] notes = new double[] { 523.25, 659.25, 783.99, 1046.50 };
            double[] starts = new double[] { 0.0, 0.09, 0.18, 0.27 };
            for (int i = 0; i < total; i++)
            {
                double t = (double)i / sr;
                double val = 0;
                for (int n = 0; n < notes.Length; n++)
                {
                    double dt = t - starts[n];
                    if (dt >= 0 && dt < 0.34)
                    {
                        double env = Math.Min(1.0, dt / 0.01) * Math.Exp(-dt * 9.5);
                        val += (Math.Sin(2.0 * Math.PI * notes[n] * dt) * 0.26 + Math.Sin(2.0 * Math.PI * notes[n] * 2.0 * dt) * 0.07) * env;
                    }
                }
                s[i] = (short)(Math.Max(-0.95, Math.Min(0.95, val)) * 27000);
            }
            return EncodePcm16Wav(s, sr);
        }

        // Cute gentle rising-falling cat "mrrp / meow~" chirp for petting clicks
        private static byte[] BuildPetMeowWav()
        {
            const int sr = 22050;
            int total = (int)(sr * 0.22);
            short[] s = new short[total];
            double phase = 0;
            for (int i = 0; i < total; i++)
            {
                double t = (double)i / sr;
                double u = t / 0.22;
                // Pitch contour: smooth cute upward meow glide then soft drop
                double freq = 580.0 + 420.0 * Math.Sin(Math.PI * Math.Pow(u, 0.78));
                phase += 2.0 * Math.PI * freq / sr;
                double env = Math.Sin(Math.PI * u) * Math.Exp(-u * 1.1);
                double val = (Math.Sin(phase) * 0.28 + Math.Sin(phase * 2.0) * 0.11 + Math.Sin(phase * 3.0) * 0.04) * env;
                s[i] = (short)(Math.Max(-0.9, Math.Min(0.9, val)) * 24000);
            }
            return EncodePcm16Wav(s, sr);
        }
    }

    internal static class PetUiHelpers
    {
        public static SolidColorBrush BrushFromHex(string hex)
        {
            var c = (Color)ColorConverter.ConvertFromString(hex);
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        public static Rect GetWorkAreaForPointDip(Visual visual, double dipX, double dipY)
        {
            double scaleX = 1.0, scaleY = 1.0;
            try
            {
                var src = PresentationSource.FromVisual(visual);
                if (src != null && src.CompositionTarget != null)
                {
                    var m = src.CompositionTarget.TransformToDevice;
                    scaleX = m.M11;
                    scaleY = m.M22;
                }
            }
            catch { }

            try
            {
                int px = (int)Math.Round(dipX * scaleX);
                int py = (int)Math.Round(dipY * scaleY);
                var scr = WfScreen.FromPoint(new System.Drawing.Point(px, py));
                var wa = scr.WorkingArea;
                return new Rect(wa.Left / scaleX, wa.Top / scaleY, wa.Width / scaleX, wa.Height / scaleY);
            }
            catch
            {
                return SystemParameters.WorkArea;
            }
        }

        public static Button CreatePillButton(string text, string bgHex, string fgHex, string borderHex, RoutedEventHandler onClick)
        {
            var btn = new Button
            {
                Content = text,
                Foreground = BrushFromHex(fgHex),
                Background = BrushFromHex(bgHex),
                BorderBrush = BrushFromHex(borderHex),
                BorderThickness = new Thickness(1),
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Padding = new Thickness(9, 4, 9, 4),
                Cursor = Cursors.Hand,
                SnapsToDevicePixels = true
            };

            // Clean rounded button template
            var tpl = new ControlTemplate(typeof(Button));
            var borderFactory = new FrameworkElementFactory(typeof(Border));
            borderFactory.Name = "bd";
            borderFactory.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
            borderFactory.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Button.BorderBrushProperty));
            borderFactory.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Button.BorderThicknessProperty));
            borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
            borderFactory.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Button.PaddingProperty));

            var cpFactory = new FrameworkElementFactory(typeof(ContentPresenter));
            cpFactory.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cpFactory.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            borderFactory.AppendChild(cpFactory);
            tpl.VisualTree = borderFactory;

            var hoverTrigger = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hoverTrigger.Setters.Add(new Setter(UIElement.OpacityProperty, 0.88));
            tpl.Triggers.Add(hoverTrigger);

            btn.Template = tpl;
            if (onClick != null) btn.Click += onClick;
            return btn;
        }
    }

    /// <summary>
    /// Persistent floating speech bubble showing configurable CPU, GPU, RAM, and live Gemini detection metrics.
    /// Supports both Standard mode and sleek single-row Minimal mode (triple-click to open webpage) + Light/Dark theme sync.
    /// </summary>
    internal class StatusBubbleWindow : Window
    {
        private readonly MonitorEngine _engine;
        private readonly Action _onOpenWeb;
        private readonly Action _onCheckNow;
        private readonly Action _onOpenSettings;
        private readonly Action _onHideBubble;
        private readonly Action _onToggleMinimal;
        private readonly Action _onToggleTheme;
        private readonly Action<double, double> _onPositionSaved;
        private readonly Action _onResetPosition;
        private readonly Action<string> _onSwitchProfile;

        private readonly Border _card;
        private readonly DropShadowEffect _shadow;
        private readonly Grid _headGrid;
        private readonly StackPanel _rowsPanel;
        private readonly StackPanel _minimalRow;
        private readonly Button _btnOpenWeb;
        private readonly Button _btnCheck;
        private readonly Button _btnSet;
        private readonly Button _btnClose;
        private readonly TextBlock _headerStatus;
        private readonly Ellipse _statusDot;
        private MenuItem _switchProfileMenu;

        private bool _isMinimalMode = false;
        private int _tripleClickCount = 0;
        private DateTime _lastClickAt = DateTime.MinValue;

        // Manual drag-to-reposition state
        private bool _mouseDown = false;
        private bool _isDragging = false;
        private Point _dragStartScreen;
        private double _dragStartLeft;
        private double _dragStartTop;

        public bool IsDraggingBox { get { return _isDragging; } }

        public StatusBubbleWindow(
            MonitorEngine engine,
            Action onOpenWeb,
            Action onCheckNow,
            Action onOpenSettings,
            Action onHideBubble,
            Action onToggleMinimal,
            Action onToggleTheme,
            Action<double, double> onPositionSaved,
            Action onResetPosition,
            Action<string> onSwitchProfile)
        {
            _engine = engine;
            _onOpenWeb = onOpenWeb;
            _onCheckNow = onCheckNow;
            _onOpenSettings = onOpenSettings;
            _onHideBubble = onHideBubble;
            _onToggleMinimal = onToggleMinimal;
            _onToggleTheme = onToggleTheme;
            _onPositionSaved = onPositionSaved;
            _onResetPosition = onResetPosition;
            _onSwitchProfile = onSwitchProfile;

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;

            _shadow = new DropShadowEffect
            {
                Color = Color.FromRgb(10, 14, 30),
                BlurRadius = 14,
                ShadowDepth = 3,
                Opacity = 0.55
            };

            _card = new Border
            {
                Background = PetUiHelpers.BrushFromHex("#EC11182C"),
                BorderBrush = PetUiHelpers.BrushFromHex("#88A78BFA"),
                BorderThickness = new Thickness(1.3),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(11, 9, 11, 9),
                Margin = new Thickness(8),
                MinWidth = 196,
                MaxWidth = 250,
                Cursor = Cursors.SizeAll,
                Effect = _shadow
            };

            var rootStack = new StackPanel();

            // Compact Header (hidden in Minimal mode)
            _headGrid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            _headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _statusDot = new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = PetUiHelpers.BrushFromHex("#38BDF8"),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0)
            };
            Grid.SetColumn(_statusDot, 0);
            _headGrid.Children.Add(_statusDot);

            _headerStatus = new TextBlock
            {
                Text = "Gemini 猫猫监控中",
                Foreground = PetUiHelpers.BrushFromHex("#E9D5FF"),
                FontSize = 11.5,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(_headerStatus, 1);
            _headGrid.Children.Add(_headerStatus);

            var quickIcons = new StackPanel { Orientation = Orientation.Horizontal };
            _btnCheck = CreateMiniIcon("↻", "立即检测一次", delegate { if (_onCheckNow != null) _onCheckNow(); });
            _btnSet = CreateMiniIcon("⚙", "配置显示项目与桌宠设置", delegate { if (_onOpenSettings != null) _onOpenSettings(); });
            _btnClose = CreateMiniIcon("×", "收起常驻气泡（右键或设置可重新开启）", delegate { if (_onHideBubble != null) _onHideBubble(); });
            quickIcons.Children.Add(_btnCheck);
            quickIcons.Children.Add(_btnSet);
            quickIcons.Children.Add(_btnClose);
            Grid.SetColumn(quickIcons, 2);
            _headGrid.Children.Add(quickIcons);

            rootStack.Children.Add(_headGrid);

            // Standard mode vertical metrics container
            _rowsPanel = new StackPanel { Margin = new Thickness(0, 0, 0, 7) };
            rootStack.Children.Add(_rowsPanel);

            // Minimal mode single-row horizontal metrics container
            _minimalRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            rootStack.Children.Add(_minimalRow);

            // Bottom Action Bar with explicit "打开网页" button (hidden in Minimal mode)
            _btnOpenWeb = PetUiHelpers.CreatePillButton(
                "🌐 打开网页 · 检测详情",
                "#2E38BDF8",
                "#E0F2FE",
                "#6638BDF8",
                delegate { if (_onOpenWeb != null) _onOpenWeb(); }
            );
            _btnOpenWeb.HorizontalAlignment = HorizontalAlignment.Stretch;
            rootStack.Children.Add(_btnOpenWeb);

            _card.Child = rootStack;
            _card.MouseLeftButtonDown += OnCardMouseLeftDown;
            _card.MouseMove += OnCardMouseMove;
            _card.MouseLeftButtonUp += OnCardMouseLeftUp;
            _card.LostMouseCapture += delegate { if (_mouseDown) FinishCardDrag(false); };
            _card.ContextMenu = BuildBubbleContextMenu();
            _card.ContextMenuOpening += delegate { RefreshProfileSubmenu(); };
            Content = _card;

            SourceInitialized += delegate { PetWin32.ApplyToolWindowStyle(this, true); };
        }

        private ContextMenu BuildBubbleContextMenu()
        {
            var cm = new ContextMenu();
            _switchProfileMenu = new MenuItem { Header = "🎯 切换检测目标 / IP" };
            var mResetCurPos = new MenuItem { Header = "📍 重置当前姿态气泡相对位置（恢复默认）" };
            mResetCurPos.Click += delegate { if (_onResetPosition != null) _onResetPosition(); };
            var mMin = new MenuItem { Header = "✨ 切换极简 / 标准气泡模式" };
            mMin.Click += delegate { if (_onToggleMinimal != null) _onToggleMinimal(); };
            var mTheme = new MenuItem { Header = "🌗 切换日间 / 夜间主题（同步网页）" };
            mTheme.Click += delegate { if (_onToggleTheme != null) _onToggleTheme(); };
            var mWeb = new MenuItem { Header = "🌐 打开检测详情网页" };
            mWeb.Click += delegate { if (_onOpenWeb != null) _onOpenWeb(); };
            var mChk = new MenuItem { Header = "🔍 立即检测当前目标" };
            mChk.Click += delegate { if (_onCheckNow != null) _onCheckNow(); };
            var mSet = new MenuItem { Header = "⚙️ 桌宠、IP 与气泡设置..." };
            mSet.Click += delegate { if (_onOpenSettings != null) _onOpenSettings(); };
            var mHide = new MenuItem { Header = "🙈 隐藏常驻气泡" };
            mHide.Click += delegate { if (_onHideBubble != null) _onHideBubble(); };

            cm.Items.Add(_switchProfileMenu);
            cm.Items.Add(mResetCurPos);
            cm.Items.Add(new Separator());
            cm.Items.Add(mMin);
            cm.Items.Add(mTheme);
            cm.Items.Add(new Separator());
            cm.Items.Add(mWeb);
            cm.Items.Add(mChk);
            cm.Items.Add(mSet);
            cm.Items.Add(new Separator());
            cm.Items.Add(mHide);
            return cm;
        }

        private void RefreshProfileSubmenu()
        {
            if (_switchProfileMenu == null || _engine == null) return;
            _switchProfileMenu.Items.Clear();
            var cfg = _engine.GetConfigSnapshot();
            if (cfg.monitorProfiles == null) return;
            foreach (var prof in cfg.monitorProfiles)
            {
                if (prof == null) continue;
                string pid = prof.id;
                bool isAct = pid.Equals(cfg.activeProfileId, StringComparison.OrdinalIgnoreCase);
                string tag = prof.type == "gemini" ? "Gemini" : prof.type.ToUpperInvariant();
                var item = new MenuItem
                {
                    Header = string.Format("{0}{1}  [{2}]", isAct ? "✓ " : "    ", prof.name, tag),
                    FontWeight = isAct ? FontWeights.Bold : FontWeights.Normal
                };
                item.Click += delegate { if (_onSwitchProfile != null) _onSwitchProfile(pid); };
                _switchProfileMenu.Items.Add(item);
            }
        }

        private void OnCardMouseLeftDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            _mouseDown = true;
            _isDragging = false;
            _dragStartScreen = PointToScreen(e.GetPosition(this));
            _dragStartLeft = Left;
            _dragStartTop = Top;
            _card.CaptureMouse();
            e.Handled = true;
        }

        private void OnCardMouseMove(object sender, MouseEventArgs e)
        {
            if (!_mouseDown) return;
            Point cur = PointToScreen(e.GetPosition(this));
            double dxPx = cur.X - _dragStartScreen.X;
            double dyPx = cur.Y - _dragStartScreen.Y;
            if (!_isDragging && (Math.Abs(dxPx) > 5 || Math.Abs(dyPx) > 5))
            {
                _isDragging = true;
            }
            if (_isDragging)
            {
                double sx = 1.0, sy = 1.0;
                var src = PresentationSource.FromVisual(this);
                if (src != null && src.CompositionTarget != null)
                {
                    sx = src.CompositionTarget.TransformToDevice.M11;
                    sy = src.CompositionTarget.TransformToDevice.M22;
                }
                Left = _dragStartLeft + dxPx / sx;
                Top = _dragStartTop + dyPx / sy;
            }
        }

        private void OnCardMouseLeftUp(object sender, MouseButtonEventArgs e)
        {
            if (!_mouseDown) return;
            FinishCardDrag(true);
            e.Handled = true;
        }

        private void FinishCardDrag(bool allowClick)
        {
            bool wasDragging = _isDragging;
            _mouseDown = false;
            _isDragging = false;
            if (_card.IsMouseCaptured) _card.ReleaseMouseCapture();

            if (wasDragging)
            {
                var wa = PetUiHelpers.GetWorkAreaForPointDip(this, Left + ActualWidth / 2, Top + ActualHeight / 2);
                double bw = ActualWidth > 10 ? ActualWidth : 200;
                double bh = ActualHeight > 10 ? ActualHeight : 60;
                Left = Math.Max(wa.Left + 2, Math.Min(wa.Right - bw - 2, Left));
                Top = Math.Max(wa.Top + 2, Math.Min(wa.Bottom - bh - 2, Top));
                if (_onPositionSaved != null) _onPositionSaved(Left, Top);
            }
            else if (allowClick && _isMinimalMode)
            {
                DateTime now = DateTime.Now;
                if ((now - _lastClickAt).TotalMilliseconds <= 700)
                {
                    _tripleClickCount++;
                }
                else
                {
                    _tripleClickCount = 1;
                }
                _lastClickAt = now;

                if (_tripleClickCount >= 3)
                {
                    _tripleClickCount = 0;
                    if (_onOpenWeb != null) _onOpenWeb();
                }
            }
        }

        private static Button CreateMiniIcon(string symbol, string tip, RoutedEventHandler onClick)
        {
            var b = new Button
            {
                Content = symbol,
                ToolTip = tip,
                Foreground = PetUiHelpers.BrushFromHex("#94A3B8"),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                FontSize = 12,
                Padding = new Thickness(4, 0, 4, 0),
                Cursor = Cursors.Hand
            };
            b.Click += onClick;
            return b;
        }

        public void UpdateMetrics(Dictionary<string, object> snap, MonitorConfig cfg)
        {
            if (snap == null || cfg == null) return;

            bool isLight = (cfg.theme == "light");
            bool isMinimal = cfg.petBubbleMinimalMode;
            _isMinimalMode = isMinimal;

            Opacity = Math.Max(0.25, Math.Min(1.0, cfg.petBubbleOpacity));

            string status = Convert.ToString(snap["status"]);
            bool checking = Convert.ToBoolean(snap["checking"]);
            bool retrying = Convert.ToBoolean(snap["retrying"]);
            double cpu = Convert.ToDouble(snap["cpuPercent"]);
            double gpu = Convert.ToDouble(snap["gpuPercent"]);
            double ram = Convert.ToDouble(snap["ramPercent"]);
            double ramUsed = Convert.ToDouble(snap["ramUsedGb"]);
            long apiMs = Convert.ToInt64(snap["apiMs"]);
            long pingMs = Convert.ToInt64(snap["pingMs"]);
            string ip = Convert.ToString(snap["ip"]);
            string country = Convert.ToString(snap["country"]);
            double passRate = Convert.ToDouble(snap["passRate"]);
            string activeTargetName = snap.ContainsKey("activeTargetName") ? Convert.ToString(snap["activeTargetName"]) : "Gemini 服务";
            string activeTargetType = snap.ContainsKey("activeTargetType") ? Convert.ToString(snap["activeTargetType"]) : "gemini";
            string activeTargetAddr = snap.ContainsKey("activeTargetAddress") ? Convert.ToString(snap["activeTargetAddress"]) : "";
            bool isGeminiMode = (activeTargetType == "gemini");
            string shortTargetCaption = isGeminiMode ? "Gemini" : (activeTargetName.Length > 10 ? activeTargetAddr : activeTargetName);
            if (shortTargetCaption.Length > 12) shortTargetCaption = shortTargetCaption.Substring(0, 12);

            // Theme-aware colors
            string cardBg = isLight ? "#F2FFFFFF" : "#EC11182C";
            string primaryText = isLight ? "#0F172A" : "#F1F5F9";
            string mutedText = isLight ? "#64748B" : "#94A3B8";
            string headerText = isLight ? "#5B21B6" : "#E9D5FF";
            string trackBg = isLight ? "#E2E8F0" : "#24314D";
            string dividerHex = isLight ? "#220F172A" : "#26CBD5E1";

            string okCol = isLight ? "#059669" : "#34D399";
            string warnCol = isLight ? "#D97706" : "#F59E0B";
            string errCol = isLight ? "#DC2626" : "#F87171";
            string infoCol = isLight ? "#0284C7" : "#38BDF8";
            string purpleCol = isLight ? "#7C3AED" : "#A78BFA";
            string pinkCol = isLight ? "#DB2777" : "#EC4899";

            string dotHex = infoCol;
            string borderHex = isLight ? "#99A78BFA" : "#88A78BFA";
            string statusLabel = "检测中...";
            string shortStatus = "检测中";
            if (status == "ok") { dotHex = okCol; borderHex = isLight ? "#888B5CF6" : "#77A78BFA"; statusLabel = isGeminiMode ? "Gemini 正常" : (shortTargetCaption + " 正常"); shortStatus = "正常"; }
            else if (status == "degraded") { dotHex = warnCol; borderHex = "#AAF59E0B"; statusLabel = retrying ? "波动重试中" : "部分异常"; shortStatus = retrying ? "重试中" : "波动"; }
            else if (status == "down") { dotHex = errCol; borderHex = "#CCEF4444"; statusLabel = "无法访问!"; shortStatus = "离线"; }
            else if (status == "paused") { dotHex = mutedText; borderHex = isLight ? "#8894A3B8" : "#6694A3B8"; statusLabel = "已暂停监控"; shortStatus = "暂停"; }

            _card.Background = PetUiHelpers.BrushFromHex(cardBg);
            _card.BorderBrush = PetUiHelpers.BrushFromHex(borderHex);
            _shadow.Color = isLight ? Color.FromRgb(100, 116, 139) : Color.FromRgb(10, 14, 30);
            _shadow.Opacity = isLight ? 0.28 : 0.55;

            if (isMinimal)
            {
                _headGrid.Visibility = Visibility.Collapsed;
                _rowsPanel.Visibility = Visibility.Collapsed;
                _btnOpenWeb.Visibility = Visibility.Collapsed;
                _minimalRow.Visibility = Visibility.Visible;

                _card.MinWidth = 0;
                _card.MaxWidth = 720;
                _card.Padding = new Thickness(10, 6, 10, 5);
                _card.CornerRadius = new CornerRadius(12);
                _card.Cursor = Cursors.Hand;
                _card.ToolTip = "拖动可保存当前姿态（上/下/左/右/悬浮）相对位置 · 连点 3 下打开网页 · 右键菜单";

                _minimalRow.Children.Clear();
                int count = 0;
                Action<string, string, string, bool> addCell = delegate(string val, string name, string colHex, bool withDot)
                {
                    if (count > 0)
                    {
                        _minimalRow.Children.Add(new Border
                        {
                            Width = 1,
                            Height = 20,
                            Background = PetUiHelpers.BrushFromHex(dividerHex),
                            VerticalAlignment = VerticalAlignment.Center,
                            Margin = new Thickness(8, 0, 8, 0)
                        });
                    }
                    _minimalRow.Children.Add(BuildMinimalCell(val, name, colHex, mutedText, withDot));
                    count++;
                };

                if (cfg.petBubbleShowCpu)
                {
                    string cCol = cpu >= 88 ? errCol : (cpu >= 70 ? warnCol : infoCol);
                    addCell(string.Format("{0:0}%", cpu), "CPU", cCol, false);
                }
                if (cfg.petBubbleShowGpu)
                {
                    string gCol = gpu >= 88 ? errCol : (gpu >= 70 ? warnCol : purpleCol);
                    addCell(string.Format("{0:0}%", gpu), "GPU", gCol, false);
                }
                if (cfg.petBubbleShowRam)
                {
                    string rCol = ram >= 88 ? errCol : (ram >= 75 ? warnCol : pinkCol);
                    addCell(string.Format("{0:0}%", ram), "RAM", rCol, false);
                }
                if (cfg.petBubbleShowGemini)
                {
                    addCell(shortStatus, shortTargetCaption, dotHex, true);
                }
                if (cfg.petBubbleShowApiMs)
                {
                    string apiText = apiMs >= 0 ? (apiMs + "ms") : (status == "checking" ? "--" : "超时");
                    string apiCol = apiMs >= 0 ? (apiMs > 1200 ? warnCol : okCol) : errCol;
                    addCell(apiText, isGeminiMode ? "API延迟" : "目标延迟", apiCol, false);
                }
                if (cfg.petBubbleShowPingMs)
                {
                    string pText = pingMs >= 0 ? (pingMs + "ms") : "--";
                    string pCol = pingMs >= 0 ? (pingMs > 250 ? warnCol : infoCol) : mutedText;
                    addCell(pText, "Ping", pCol, false);
                }
                if (cfg.petBubbleShowPassRate)
                {
                    string prCol = passRate < cfg.minPassRatePercent ? errCol : okCol;
                    addCell(string.Format("{0:0.#}%", passRate), "通过率", prCol, false);
                }
                if (cfg.petBubbleShowIp)
                {
                    string ipDisp = string.IsNullOrEmpty(ip) ? "--" : ip;
                    addCell(ipDisp, string.IsNullOrEmpty(country) ? "出口IP" : ("IP·" + country), primaryText, false);
                }

                if (count == 0)
                {
                    addCell("右键配置", "显示项", mutedText, false);
                }
                return;
            }

            // Standard Mode
            _headGrid.Visibility = Visibility.Visible;
            _rowsPanel.Visibility = Visibility.Visible;
            _btnOpenWeb.Visibility = Visibility.Visible;
            _minimalRow.Visibility = Visibility.Collapsed;

            _card.MinWidth = 196;
            _card.MaxWidth = 250;
            _card.Padding = new Thickness(11, 9, 11, 9);
            _card.CornerRadius = new CornerRadius(14);
            _card.Cursor = Cursors.SizeAll;
            _card.ToolTip = "拖动气泡可保存当前姿态（上/下/左/右/悬浮）的相对位置（右键可重置默认）";

            _statusDot.Fill = PetUiHelpers.BrushFromHex(dotHex);
            _headerStatus.Text = checking ? "探测中..." : (isGeminiMode ? "Gemini 猫猫" : activeTargetName);
            _headerStatus.Foreground = PetUiHelpers.BrushFromHex(headerText);
            _btnCheck.Foreground = PetUiHelpers.BrushFromHex(mutedText);
            _btnSet.Foreground = PetUiHelpers.BrushFromHex(mutedText);
            _btnClose.Foreground = PetUiHelpers.BrushFromHex(mutedText);

            _btnOpenWeb.Background = PetUiHelpers.BrushFromHex(isLight ? "#1D0284C7" : "#2E38BDF8");
            _btnOpenWeb.Foreground = PetUiHelpers.BrushFromHex(isLight ? "#0369A1" : "#E0F2FE");
            _btnOpenWeb.BorderBrush = PetUiHelpers.BrushFromHex(isLight ? "#550284C7" : "#6638BDF8");

            _rowsPanel.Children.Clear();
            int visibleCount = 0;

            if (cfg.petBubbleShowCpu)
            {
                _rowsPanel.Children.Add(BuildMeterRow("CPU", cpu, string.Format("{0:0}%", cpu), infoCol, mutedText, primaryText, trackBg));
                visibleCount++;
            }
            if (cfg.petBubbleShowGpu)
            {
                _rowsPanel.Children.Add(BuildMeterRow("GPU", gpu, string.Format("{0:0}%", gpu), purpleCol, mutedText, primaryText, trackBg));
                visibleCount++;
            }
            if (cfg.petBubbleShowRam)
            {
                _rowsPanel.Children.Add(BuildMeterRow("RAM", ram, string.Format("{0:0}% ({1:0.0}G)", ram, ramUsed), pinkCol, mutedText, primaryText, trackBg));
                visibleCount++;
            }

            if (cfg.petBubbleShowGemini)
            {
                _rowsPanel.Children.Add(BuildKvRow("网络状态", statusLabel, dotHex, mutedText));
                visibleCount++;
            }
            if (cfg.petBubbleShowApiMs)
            {
                string apiText = apiMs >= 0 ? (apiMs + " ms") : (status == "checking" ? "--" : "不可达");
                string apiCol = apiMs >= 0 ? (apiMs > 1200 ? warnCol : okCol) : errCol;
                _rowsPanel.Children.Add(BuildKvRow(isGeminiMode ? "API 延迟" : "目标延迟", apiText, apiCol, mutedText));
                visibleCount++;
            }
            if (cfg.petBubbleShowPingMs)
            {
                string pText = pingMs >= 0 ? (pingMs + " ms") : "--";
                string pCol = pingMs >= 0 ? (pingMs > 250 ? warnCol : infoCol) : mutedText;
                _rowsPanel.Children.Add(BuildKvRow("ICMP Ping", pText, pCol, mutedText));
                visibleCount++;
            }
            if (cfg.petBubbleShowPassRate)
            {
                string prCol = passRate < cfg.minPassRatePercent ? errCol : okCol;
                _rowsPanel.Children.Add(BuildKvRow("近期通过率", string.Format("{0:0.#}%", passRate), prCol, mutedText));
                visibleCount++;
            }
            if (cfg.petBubbleShowIp)
            {
                string ipDisp = string.IsNullOrEmpty(ip) ? "获取中..." : (string.IsNullOrEmpty(country) ? ip : (ip + " · " + country));
                _rowsPanel.Children.Add(BuildKvRow("出口 IP", ipDisp, primaryText, mutedText));
                visibleCount++;
            }

            if (visibleCount == 0)
            {
                _rowsPanel.Children.Add(new TextBlock
                {
                    Text = "点击右上角 ⚙ 选择要显示的监控项",
                    Foreground = PetUiHelpers.BrushFromHex(mutedText),
                    FontSize = 11,
                    Margin = new Thickness(0, 2, 0, 2)
                });
            }
        }

        private static UIElement BuildMinimalCell(string valueText, string labelText, string valueColorHex, string captionColorHex, bool showDot)
        {
            var sp = new StackPanel
            {
                Orientation = Orientation.Vertical,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            var valRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Center
            };

            if (showDot)
            {
                valRow.Children.Add(new Ellipse
                {
                    Width = 6.5,
                    Height = 6.5,
                    Fill = PetUiHelpers.BrushFromHex(valueColorHex),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 4, 0)
                });
            }

            valRow.Children.Add(new TextBlock
            {
                Text = valueText,
                Foreground = PetUiHelpers.BrushFromHex(valueColorHex),
                FontFamily = new FontFamily("Consolas, Segoe UI Variable, Microsoft YaHei UI"),
                FontSize = 12.2,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center
            });

            var caption = new TextBlock
            {
                Text = labelText,
                Foreground = PetUiHelpers.BrushFromHex(captionColorHex),
                FontSize = 9.2,
                FontWeight = FontWeights.Medium,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 1, 0, 0)
            };

            sp.Children.Add(valRow);
            sp.Children.Add(caption);
            return sp;
        }

        private static UIElement BuildMeterRow(string label, double pct, string valText, string baseColorHex, string mutedHex, string primaryHex, string trackHex)
        {
            string barColor = pct >= 88 ? "#EF4444" : (pct >= 70 ? "#F59E0B" : baseColorHex);

            var grid = new Grid { Margin = new Thickness(0, 2, 0, 3) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var lbl = new TextBlock
            {
                Text = label,
                Foreground = PetUiHelpers.BrushFromHex(mutedHex),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(lbl, 0);
            grid.Children.Add(lbl);

            var track = new Border
            {
                Height = 6,
                CornerRadius = new CornerRadius(3),
                Background = PetUiHelpers.BrushFromHex(trackHex),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 7, 0),
                MinWidth = 68
            };
            double clamped = Math.Max(0, Math.Min(100, pct));
            var fillGrid = new Grid();
            fillGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.5, clamped), GridUnitType.Star) });
            fillGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.01, 100.0 - clamped), GridUnitType.Star) });
            var fillBar = new Border
            {
                CornerRadius = new CornerRadius(3),
                Background = PetUiHelpers.BrushFromHex(barColor)
            };
            Grid.SetColumn(fillBar, 0);
            fillGrid.Children.Add(fillBar);
            track.Child = fillGrid;
            Grid.SetColumn(track, 1);
            grid.Children.Add(track);

            var val = new TextBlock
            {
                Text = valText,
                Foreground = PetUiHelpers.BrushFromHex(primaryHex),
                FontFamily = new FontFamily("Consolas, Segoe UI"),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(val, 2);
            grid.Children.Add(val);

            return grid;
        }

        private static UIElement BuildKvRow(string key, string value, string valueColorHex, string mutedHex)
        {
            var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var k = new TextBlock
            {
                Text = key,
                Foreground = PetUiHelpers.BrushFromHex(mutedHex),
                FontSize = 11,
                Margin = new Thickness(0, 0, 10, 0)
            };
            Grid.SetColumn(k, 0);
            grid.Children.Add(k);

            var v = new TextBlock
            {
                Text = value,
                Foreground = PetUiHelpers.BrushFromHex(valueColorHex),
                FontSize = 11.2,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Right,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(v, 1);
            grid.Children.Add(v);

            return grid;
        }
    }

    /// <summary>
    /// Cat speech & alert dialog box (replaces Windows MessageBox system popups with cat hissing dialog!).
    /// Supports Light & Dark theme synchronization.
    /// </summary>
    internal class CatDialogWindow : Window
    {
        private readonly Border _card;
        private readonly DropShadowEffect _shadow;
        private readonly StackPanel _headerRow;
        private readonly TextBlock _badgeText;
        private readonly TextBlock _timeText;
        private readonly TextBlock _titleText;
        private readonly TextBlock _bodyText;
        private readonly StackPanel _buttonRow;

        private readonly Action _onOpenWeb;
        private readonly Action _onRetryNow;
        private readonly Action _onDismiss;
        private readonly Action<double, double> _onPositionSaved;
        private readonly Action _onResetPosition;

        private string _lastAlertLevel = "info";
        private string _lastAlertTitle = "";
        private string _lastAlertMsg = "";
        private string _lastAlertTime = "";
        private string _lastChatMsg = "";

        private bool _mouseDown = false;
        private bool _isDragging = false;
        private Point _dragStartScreen;
        private double _dragStartLeft;
        private double _dragStartTop;

        public bool IsAlertMode { get; private set; }
        public bool IsDraggingBox { get { return _isDragging; } }

        public CatDialogWindow(Action onOpenWeb, Action onRetryNow, Action onDismiss, Action<double, double> onPositionSaved, Action onResetPosition)
        {
            _onOpenWeb = onOpenWeb;
            _onRetryNow = onRetryNow;
            _onDismiss = onDismiss;
            _onPositionSaved = onPositionSaved;
            _onResetPosition = onResetPosition;

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            ShowActivated = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;

            _shadow = new DropShadowEffect
            {
                Color = Color.FromRgb(10, 10, 26),
                BlurRadius = 18,
                ShadowDepth = 4,
                Opacity = 0.62
            };

            _card = new Border
            {
                Background = PetUiHelpers.BrushFromHex("#F413192D"),
                BorderBrush = PetUiHelpers.BrushFromHex("#CCA78BFA"),
                BorderThickness = new Thickness(1.6),
                CornerRadius = new CornerRadius(16),
                Padding = new Thickness(14, 11, 14, 11),
                Margin = new Thickness(10),
                MaxWidth = 320,
                MinWidth = 175,
                Effect = _shadow
            };

            var stack = new StackPanel();

            _headerRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 5) };
            _badgeText = new TextBlock
            {
                Text = "🐱 Gemini 猫猫",
                Foreground = PetUiHelpers.BrushFromHex("#C4B5FD"),
                FontSize = 11.5,
                FontWeight = FontWeights.Bold
            };
            _timeText = new TextBlock
            {
                Text = "",
                Foreground = PetUiHelpers.BrushFromHex("#64748B"),
                FontFamily = new FontFamily("Consolas, Segoe UI"),
                FontSize = 10.5,
                Margin = new Thickness(8, 1, 0, 0)
            };
            _headerRow.Children.Add(_badgeText);
            _headerRow.Children.Add(_timeText);
            stack.Children.Add(_headerRow);

            _titleText = new TextBlock
            {
                Text = "",
                Foreground = PetUiHelpers.BrushFromHex("#F8FAFC"),
                FontSize = 13,
                FontWeight = FontWeights.Bold,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 4)
            };
            stack.Children.Add(_titleText);

            _bodyText = new TextBlock
            {
                Text = "",
                Foreground = PetUiHelpers.BrushFromHex("#CBD5E1"),
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 18
            };
            stack.Children.Add(_bodyText);

            _buttonRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 10, 0, 0)
            };
            stack.Children.Add(_buttonRow);

            _card.Child = stack;
            _card.Cursor = Cursors.SizeAll;
            _card.ToolTip = "拖动对话框可保存当前姿态的相对位置（右键可恢复默认）";
            _card.MouseLeftButtonDown += OnDialogMouseDown;
            _card.MouseMove += OnDialogMouseMove;
            _card.MouseLeftButtonUp += OnDialogMouseUp;
            _card.LostMouseCapture += delegate { if (_mouseDown) FinishDialogDrag(); };
            var dMenu = new ContextMenu();
            var mResetDlg = new MenuItem { Header = "📍 恢复当前姿态对话框默认位置" };
            mResetDlg.Click += delegate { if (_onResetPosition != null) _onResetPosition(); };
            dMenu.Items.Add(mResetDlg);
            _card.ContextMenu = dMenu;
            Content = _card;

            SourceInitialized += delegate { PetWin32.ApplyToolWindowStyle(this, true); };
        }

        private void OnDialogMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            _mouseDown = true;
            _isDragging = false;
            _dragStartScreen = PointToScreen(e.GetPosition(this));
            _dragStartLeft = Left;
            _dragStartTop = Top;
            _card.CaptureMouse();
            e.Handled = true;
        }

        private void OnDialogMouseMove(object sender, MouseEventArgs e)
        {
            if (!_mouseDown) return;
            Point cur = PointToScreen(e.GetPosition(this));
            double dxPx = cur.X - _dragStartScreen.X;
            double dyPx = cur.Y - _dragStartScreen.Y;
            if (!_isDragging && (Math.Abs(dxPx) > 5 || Math.Abs(dyPx) > 5)) _isDragging = true;
            if (_isDragging)
            {
                double sx = 1.0, sy = 1.0;
                var src = PresentationSource.FromVisual(this);
                if (src != null && src.CompositionTarget != null)
                {
                    sx = src.CompositionTarget.TransformToDevice.M11;
                    sy = src.CompositionTarget.TransformToDevice.M22;
                }
                Left = _dragStartLeft + dxPx / sx;
                Top = _dragStartTop + dyPx / sy;
            }
        }

        private void OnDialogMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!_mouseDown) return;
            FinishDialogDrag();
            e.Handled = true;
        }

        private void FinishDialogDrag()
        {
            bool wasDragging = _isDragging;
            _mouseDown = false;
            _isDragging = false;
            if (_card.IsMouseCaptured) _card.ReleaseMouseCapture();
            if (wasDragging)
            {
                var wa = PetUiHelpers.GetWorkAreaForPointDip(this, Left + ActualWidth / 2, Top + ActualHeight / 2);
                double dw = ActualWidth > 10 ? ActualWidth : 260;
                double dh = ActualHeight > 10 ? ActualHeight : 80;
                Left = Math.Max(wa.Left + 2, Math.Min(wa.Right - dw - 2, Left));
                Top = Math.Max(wa.Top + 2, Math.Min(wa.Bottom - dh - 2, Top));
                if (_onPositionSaved != null) _onPositionSaved(Left, Top);
            }
        }

        public void ApplyTheme(bool isLight, double bubbleOpacity)
        {
            Opacity = IsAlertMode ? Math.Max(0.86, bubbleOpacity) : Math.Max(0.30, bubbleOpacity);
            if (!IsVisible) return;
            if (IsAlertMode)
            {
                ShowAlert(_lastAlertLevel, _lastAlertTitle, _lastAlertMsg, _lastAlertTime, isLight);
            }
            else
            {
                ShowChat(_lastChatMsg, isLight);
            }
        }

        public void ShowChat(string message, bool isLight)
        {
            IsAlertMode = false;
            _lastChatMsg = message ?? "";
            _card.Background = PetUiHelpers.BrushFromHex(isLight ? "#F6FFFFFF" : "#F0161D36");
            _card.BorderBrush = PetUiHelpers.BrushFromHex(isLight ? "#AA8B5CF6" : "#BBA78BFA");
            _shadow.Color = isLight ? Color.FromRgb(100, 116, 139) : Color.FromRgb(10, 10, 26);
            _shadow.Opacity = isLight ? 0.28 : 0.60;
            _card.MinWidth = 140;
            _card.MaxWidth = 260;

            _headerRow.Visibility = Visibility.Collapsed;
            _titleText.Visibility = Visibility.Collapsed;
            _bodyText.Text = _lastChatMsg;
            _bodyText.Foreground = PetUiHelpers.BrushFromHex(isLight ? "#1E1B4B" : "#F3E8FF");
            _buttonRow.Visibility = Visibility.Collapsed;
            _buttonRow.Children.Clear();
        }

        public void ShowAlert(string level, string title, string message, string timestamp, bool isLight)
        {
            IsAlertMode = true;
            _lastAlertLevel = level ?? "info";
            _lastAlertTitle = title ?? "Gemini 猫猫提醒";
            _lastAlertMsg = message ?? "";
            _lastAlertTime = timestamp ?? DateTime.Now.ToString("HH:mm:ss");

            _card.MinWidth = 265;
            _card.MaxWidth = 335;
            _shadow.Color = isLight ? Color.FromRgb(71, 85, 105) : Color.FromRgb(10, 10, 26);
            _shadow.Opacity = isLight ? 0.34 : 0.62;

            bool isErr = (level == "error");
            bool isWarn = (level == "warning");
            bool isOk = (level == "success");

            if (isErr)
            {
                _card.Background = PetUiHelpers.BrushFromHex(isLight ? "#FCFFF1F2" : "#F722101A");
                _card.BorderBrush = PetUiHelpers.BrushFromHex("#EF4444");
                _badgeText.Text = "😾 嘶哈！猫猫告警";
                _badgeText.Foreground = PetUiHelpers.BrushFromHex(isLight ? "#DC2626" : "#FCA5A5");
                _titleText.Foreground = PetUiHelpers.BrushFromHex(isLight ? "#991B1B" : "#FEE2E2");
            }
            else if (isWarn)
            {
                _card.Background = PetUiHelpers.BrushFromHex(isLight ? "#FCFFFBEB" : "#F7211A0E");
                _card.BorderBrush = PetUiHelpers.BrushFromHex("#F59E0B");
                _badgeText.Text = "🙀 喵呜！猫猫提醒";
                _badgeText.Foreground = PetUiHelpers.BrushFromHex(isLight ? "#D97706" : "#FCD34D");
                _titleText.Foreground = PetUiHelpers.BrushFromHex(isLight ? "#92400E" : "#FEF3C7");
            }
            else if (isOk)
            {
                _card.Background = PetUiHelpers.BrushFromHex(isLight ? "#FCF0FDF4" : "#F70D221C");
                _card.BorderBrush = PetUiHelpers.BrushFromHex("#10B981");
                _badgeText.Text = "✨ 喵呜~ 恢复通知";
                _badgeText.Foreground = PetUiHelpers.BrushFromHex(isLight ? "#059669" : "#6EE7B7");
                _titleText.Foreground = PetUiHelpers.BrushFromHex(isLight ? "#065F46" : "#D1FAE5");
            }
            else
            {
                _card.Background = PetUiHelpers.BrushFromHex(isLight ? "#F8FFFFFF" : "#F4131B30");
                _card.BorderBrush = PetUiHelpers.BrushFromHex("#38BDF8");
                _badgeText.Text = "🐱 Gemini 猫猫消息";
                _badgeText.Foreground = PetUiHelpers.BrushFromHex(isLight ? "#0284C7" : "#7DD3FC");
                _titleText.Foreground = PetUiHelpers.BrushFromHex(isLight ? "#0F172A" : "#F1F5F9");
            }

            _timeText.Text = _lastAlertTime;
            _headerRow.Visibility = Visibility.Visible;
            _titleText.Text = _lastAlertTitle;
            _titleText.Visibility = Visibility.Visible;
            _bodyText.Text = _lastAlertMsg;
            _bodyText.Foreground = PetUiHelpers.BrushFromHex(isLight ? "#334155" : "#E2E8F0");

            _buttonRow.Children.Clear();
            var btnWeb = PetUiHelpers.CreatePillButton(
                "🌐 打开网页",
                isLight ? "#200284C7" : "#3038BDF8",
                isLight ? "#0369A1" : "#E0F2FE",
                isLight ? "#660284C7" : "#7738BDF8",
                delegate { if (_onOpenWeb != null) _onOpenWeb(); }
            );
            btnWeb.Margin = new Thickness(0, 0, 6, 0);
            _buttonRow.Children.Add(btnWeb);

            if (isErr || isWarn)
            {
                var btnRetry = PetUiHelpers.CreatePillButton(
                    "↻ 立即重试",
                    isLight ? "#207C3AED" : "#30A78BFA",
                    isLight ? "#6D28D9" : "#EDE9FE",
                    isLight ? "#667C3AED" : "#77A78BFA",
                    delegate { if (_onRetryNow != null) _onRetryNow(); }
                );
                btnRetry.Margin = new Thickness(0, 0, 6, 0);
                _buttonRow.Children.Add(btnRetry);
            }

            string dismissLabel = isErr ? "🐾 安抚猫猫" : "知道了";
            string okBg = isErr ? (isLight ? "#DC2626" : "#45EF4444") : (isLight ? "#E2E8F0" : "#2DFFFFFF");
            string okFg = isErr ? "#FFFFFF" : (isLight ? "#0F172A" : "#FFFFFF");
            string okBd = isErr ? "#EF4444" : (isLight ? "#CBD5E1" : "#55FFFFFF");
            var btnOk = PetUiHelpers.CreatePillButton(dismissLabel, okBg, okFg, okBd, delegate
            {
                if (_onDismiss != null) _onDismiss();
            });
            _buttonRow.Children.Add(btnOk);
            _buttonRow.Visibility = Visibility.Visible;
        }
    }

    /// <summary>
    /// Native sleek Settings window for configuring the Desktop Pet and Persistent Status Bubble items.
    /// Supports Light/Dark theme synchronization and live preview for scale & opacity sliders.
    /// </summary>
    internal class PetSettingsWindow : Window
    {
        private readonly MonitorEngine _engine;
        private readonly Action _onOpenWeb;
        private readonly Action _onTestHiss;
        private readonly Action<double, double, double> _onLivePreview;
        private readonly bool _isLight;
        private readonly double _origScale;
        private readonly double _origPetOpacity;
        private readonly double _origBubbleOpacity;
        private bool _saved = false;

        private CheckBox _chkBubbleEnabled;
        private CheckBox _chkMinimalMode;
        private CheckBox _chkShowCpu;
        private CheckBox _chkShowGpu;
        private CheckBox _chkShowRam;
        private CheckBox _chkShowGemini;
        private CheckBox _chkShowApiMs;
        private CheckBox _chkShowPingMs;
        private CheckBox _chkShowIp;
        private CheckBox _chkShowPassRate;

        private CheckBox _chkAlwaysOnTop;
        private CheckBox _chkEdgeCling;
        private CheckBox _chkAutoRoam;
        private CheckBox _chkClickSound;
        private CheckBox _chkAlertSound;
        private CheckBox _chkAutoStart;
        private RadioButton _radThemeDark;
        private RadioButton _radThemeLight;
        private RadioButton _radModePet;
        private RadioButton _radModePetToast;
        private RadioButton _radModeToastOnly;
        private Slider _sldScale;
        private TextBlock _lblScaleVal;
        private Slider _sldPetOpacity;
        private TextBlock _lblPetOpacityVal;
        private Slider _sldBubbleOpacity;
        private TextBlock _lblBubbleOpacityVal;
        private ComboBox _cmbTargetProfile;
        private TextBox _txtQuickIp;
        private TextBox _txtQuickName;
        private readonly Dictionary<string, TextBox> _offDxBoxes = new Dictionary<string, TextBox>();
        private readonly Dictionary<string, TextBox> _offDyBoxes = new Dictionary<string, TextBox>();
        private readonly string _currentStateKey;

        private static readonly string[][] PosStates = new string[][]
        {
            new string[] { "top",    "上贴边" },
            new string[] { "bottom", "下贴边" },
            new string[] { "left",   "左贴边" },
            new string[] { "right",  "右贴边" },
            new string[] { "float",  "悬浮"   }
        };

        public PetSettingsWindow(MonitorEngine engine, string iconPath, string currentStateKey, Action onOpenWeb, Action onTestHiss, Action<double, double, double> onLivePreview)
        {
            _engine = engine;
            _currentStateKey = string.IsNullOrEmpty(currentStateKey) ? "float" : currentStateKey;
            _onOpenWeb = onOpenWeb;
            _onTestHiss = onTestHiss;
            _onLivePreview = onLivePreview;

            var cfg = _engine.GetConfigSnapshot();
            _isLight = (cfg.theme == "light");
            _origScale = cfg.petScale;
            _origPetOpacity = cfg.petOpacity;
            _origBubbleOpacity = cfg.petBubbleOpacity;

            Title = "Gemini 猫猫桌宠设置";
            Width = 470;
            MaxHeight = Math.Max(520, SystemParameters.WorkArea.Height - 50);
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Topmost = true;
            Background = PetUiHelpers.BrushFromHex(_isLight ? "#F1F5F9" : "#0D1324");
            Foreground = PetUiHelpers.BrushFromHex(_isLight ? "#0F172A" : "#F1F5F9");
            if (!string.IsNullOrEmpty(iconPath) && File.Exists(iconPath))
            {
                try { Icon = new BitmapImage(new Uri(iconPath, UriKind.Absolute)); } catch { }
            }

            Content = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = BuildUi(cfg)
            };
            Closed += delegate
            {
                if (!_saved && _onLivePreview != null)
                {
                    _onLivePreview(_origScale, _origPetOpacity, _origBubbleOpacity);
                }
            };
        }

        private UIElement BuildUi(MonitorConfig cfg)
        {
            string titleCol = _isLight ? "#5B21B6" : "#E9D5FF";
            string subCol = _isLight ? "#64748B" : "#94A3B8";
            string accentText = _isLight ? "#0284C7" : "#7DD3FC";
            string bodyCol = _isLight ? "#334155" : "#CBD5E1";

            var outer = new StackPanel { Margin = new Thickness(18, 14, 18, 15) };

            outer.Children.Add(new TextBlock
            {
                Text = "✨ Gemini 猫猫桌宠与常驻气泡设置",
                FontSize = 15,
                FontWeight = FontWeights.Bold,
                Foreground = PetUiHelpers.BrushFromHex(titleCol),
                Margin = new Thickness(0, 0, 0, 3)
            });
            outer.Children.Add(new TextBlock
            {
                Text = "所有更改会自动同步至 config.json 与监控网页端（含日/夜间主题）。",
                FontSize = 11.2,
                Foreground = PetUiHelpers.BrushFromHex(subCol),
                Margin = new Thickness(0, 0, 0, 10)
            });

            // Section 0: Multi-IP / Target Switcher
            var secNet = CreateSection("🎯 网络检测目标 / 手动切换 IP");
            var profileRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            profileRow.Children.Add(new TextBlock
            {
                Text = "当前目标：",
                Foreground = PetUiHelpers.BrushFromHex(bodyCol),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 8, 0)
            });
            _cmbTargetProfile = new ComboBox
            {
                FontSize = 12,
                Foreground = Brushes.Black
            };
            PopulateProfileCombo(cfg);
            profileRow.Children.Add(_cmbTargetProfile);
            secNet.Children.Add(profileRow);

            var quickGrid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            quickGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
            quickGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            quickGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _txtQuickIp = new TextBox
            {
                Text = "",
                ToolTip = "输入任意 IP（如 1.1.1.1）、IP:端口（如 192.168.1.1:80）或网址（https://...）",
                FontSize = 11.8,
                Padding = new Thickness(6, 4, 6, 4),
                Margin = new Thickness(0, 0, 6, 0),
                Background = PetUiHelpers.BrushFromHex(_isLight ? "#F8FAFC" : "#0D1324"),
                Foreground = PetUiHelpers.BrushFromHex(_isLight ? "#0F172A" : "#F1F5F9"),
                BorderBrush = PetUiHelpers.BrushFromHex(_isLight ? "#CBD5E1" : "#334155")
            };
            Grid.SetColumn(_txtQuickIp, 0);
            quickGrid.Children.Add(_txtQuickIp);

            _txtQuickName = new TextBox
            {
                Text = "",
                ToolTip = "可选别名（留空则直接用 IP 显示）",
                FontSize = 11.8,
                Padding = new Thickness(6, 4, 6, 4),
                Margin = new Thickness(0, 0, 6, 0),
                Background = PetUiHelpers.BrushFromHex(_isLight ? "#F8FAFC" : "#0D1324"),
                Foreground = PetUiHelpers.BrushFromHex(_isLight ? "#0F172A" : "#F1F5F9"),
                BorderBrush = PetUiHelpers.BrushFromHex(_isLight ? "#CBD5E1" : "#334155")
            };
            Grid.SetColumn(_txtQuickName, 1);
            quickGrid.Children.Add(_txtQuickName);

            var btnAddIp = PetUiHelpers.CreatePillButton("＋ 添加并切换", "#7C3AED", "#FFFFFF", "#A78BFA", delegate
            {
                string raw = (_txtQuickIp.Text ?? "").Trim();
                if (string.IsNullOrEmpty(raw)) return;
                string alias = (_txtQuickName.Text ?? "").Trim();
                var updated = _engine.AddOrUpdateProfile("", alias, raw, "auto", "inherit", true);
                _txtQuickIp.Text = "";
                _txtQuickName.Text = "";
                PopulateProfileCombo(updated);
            });
            Grid.SetColumn(btnAddIp, 2);
            quickGrid.Children.Add(btnAddIp);

            secNet.Children.Add(new TextBlock
            {
                Text = "快速新增 IP / IP:端口 / 网址（左填地址，右填可选别名，自动识别 ICMP/TCP/HTTP）：",
                Foreground = PetUiHelpers.BrushFromHex(subCol),
                FontSize = 10.5,
                Margin = new Thickness(0, 0, 0, 4)
            });
            secNet.Children.Add(quickGrid);
            outer.Children.Add(WrapCard(secNet));

            // Section 1: Persistent Status Bubble
            var sec1 = CreateSection("💬 常驻状态气泡配置");
            _chkBubbleEnabled = CreateCheck("开启常驻状态气泡显示（悬浮于猫猫旁）", cfg.petBubbleEnabled);
            _chkBubbleEnabled.FontWeight = FontWeights.SemiBold;
            _chkBubbleEnabled.Foreground = PetUiHelpers.BrushFromHex(accentText);
            sec1.Children.Add(_chkBubbleEnabled);

            _chkMinimalMode = CreateCheck("极简模式（单行数值 + 小字名称，无标题栏，连点3下打开网页）", cfg.petBubbleMinimalMode);
            _chkMinimalMode.Foreground = PetUiHelpers.BrushFromHex(_isLight ? "#7C3AED" : "#C4B5FD");
            sec1.Children.Add(_chkMinimalMode);

            var itemGrid = new Grid { Margin = new Thickness(12, 5, 0, 2) };
            itemGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            itemGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int r = 0; r < 4; r++) itemGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            _chkShowCpu = CreateCheck("CPU 使用率", cfg.petBubbleShowCpu);
            _chkShowGpu = CreateCheck("GPU 使用率", cfg.petBubbleShowGpu);
            _chkShowRam = CreateCheck("内存 (RAM) 使用率", cfg.petBubbleShowRam);
            _chkShowGemini = CreateCheck("Gemini 实时状态", cfg.petBubbleShowGemini);
            _chkShowApiMs = CreateCheck("Gemini API 延迟", cfg.petBubbleShowApiMs);
            _chkShowPingMs = CreateCheck("ICMP Ping 延迟", cfg.petBubbleShowPingMs);
            _chkShowIp = CreateCheck("当前出口 IP", cfg.petBubbleShowIp);
            _chkShowPassRate = CreateCheck("近期检测通过率", cfg.petBubbleShowPassRate);

            PlaceCell(itemGrid, _chkShowCpu, 0, 0);
            PlaceCell(itemGrid, _chkShowGpu, 0, 1);
            PlaceCell(itemGrid, _chkShowRam, 1, 0);
            PlaceCell(itemGrid, _chkShowGemini, 1, 1);
            PlaceCell(itemGrid, _chkShowApiMs, 2, 0);
            PlaceCell(itemGrid, _chkShowPingMs, 2, 1);
            PlaceCell(itemGrid, _chkShowIp, 3, 0);
            PlaceCell(itemGrid, _chkShowPassRate, 3, 1);
            sec1.Children.Add(itemGrid);

            // Per-state relative offset configuration (top / bottom / left / right / float)
            var posHead = new DockPanel { Margin = new Thickness(0, 8, 0, 4) };
            var btnResetAllPos = PetUiHelpers.CreatePillButton(
                "📍 全部恢复默认",
                _isLight ? "#E2E8F0" : "#1E293B",
                _isLight ? "#334155" : "#CBD5E1",
                _isLight ? "#CBD5E1" : "#475569",
                delegate
                {
                    foreach (var pair in PosStates)
                    {
                        string k = pair[0];
                        if (_offDxBoxes.ContainsKey(k)) _offDxBoxes[k].Text = "";
                        if (_offDyBoxes.ContainsKey(k)) _offDyBoxes[k].Text = "";
                    }
                    _engine.ResetBoxPositions("all", "all");
                }
            );
            DockPanel.SetDock(btnResetAllPos, Dock.Right);
            posHead.Children.Add(btnResetAllPos);
            posHead.Children.Add(new TextBlock
            {
                Text = "各姿态气泡相对位置（留空=默认，也可桌面直接拖动）：",
                Foreground = PetUiHelpers.BrushFromHex(subCol),
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center
            });
            sec1.Children.Add(posHead);

            var posGrid = new Grid { Margin = new Thickness(4, 2, 0, 2) };
            posGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
            posGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            posGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            posGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            posGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            PlaceCell(posGrid, new TextBlock { Text = "姿态", FontSize = 10.5, Foreground = PetUiHelpers.BrushFromHex(subCol), Margin = new Thickness(0, 0, 0, 3) }, 0, 0);
            PlaceCell(posGrid, new TextBlock { Text = "X 偏移 (px)", FontSize = 10.5, Foreground = PetUiHelpers.BrushFromHex(subCol), Margin = new Thickness(0, 0, 0, 3) }, 0, 1);
            PlaceCell(posGrid, new TextBlock { Text = "Y 偏移 (px)", FontSize = 10.5, Foreground = PetUiHelpers.BrushFromHex(subCol), Margin = new Thickness(0, 0, 0, 3) }, 0, 2);

            _offDxBoxes.Clear();
            _offDyBoxes.Clear();
            for (int i = 0; i < PosStates.Length; i++)
            {
                string stKey = PosStates[i][0];
                string stTitle = PosStates[i][1];
                bool isCur = stKey.Equals(_currentStateKey, StringComparison.OrdinalIgnoreCase);
                RelativeOffset curOff = null;
                if (cfg.petBubbleOffsets != null) cfg.petBubbleOffsets.TryGetValue(stKey, out curOff);

                posGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                int rowIdx = i + 1;

                var lbl = new TextBlock
                {
                    Text = isCur ? ("● " + stTitle) : ("   " + stTitle),
                    Foreground = PetUiHelpers.BrushFromHex(isCur ? (_isLight ? "#7C3AED" : "#C4B5FD") : bodyCol),
                    FontWeight = isCur ? FontWeights.Bold : FontWeights.Normal,
                    FontSize = 11.5,
                    VerticalAlignment = VerticalAlignment.Center
                };
                PlaceCell(posGrid, lbl, rowIdx, 0);

                var tbX = new TextBox
                {
                    Text = curOff != null ? curOff.dx.ToString() : "",
                    ToolTip = "相对猫猫左上角的水平偏移像素（留空使用默认）",
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 11.5,
                    Padding = new Thickness(5, 2.5, 5, 2.5),
                    Margin = new Thickness(0, 2, 6, 2),
                    Background = PetUiHelpers.BrushFromHex(_isLight ? "#F8FAFC" : "#0D1324"),
                    Foreground = PetUiHelpers.BrushFromHex(_isLight ? "#0F172A" : "#F1F5F9"),
                    BorderBrush = PetUiHelpers.BrushFromHex(_isLight ? "#CBD5E1" : "#334155")
                };
                var tbY = new TextBox
                {
                    Text = curOff != null ? curOff.dy.ToString() : "",
                    ToolTip = "相对猫猫左上角的垂直偏移像素（留空使用默认）",
                    FontFamily = new FontFamily("Consolas"),
                    FontSize = 11.5,
                    Padding = new Thickness(5, 2.5, 5, 2.5),
                    Margin = new Thickness(0, 2, 6, 2),
                    Background = PetUiHelpers.BrushFromHex(_isLight ? "#F8FAFC" : "#0D1324"),
                    Foreground = PetUiHelpers.BrushFromHex(_isLight ? "#0F172A" : "#F1F5F9"),
                    BorderBrush = PetUiHelpers.BrushFromHex(_isLight ? "#CBD5E1" : "#334155")
                };
                _offDxBoxes[stKey] = tbX;
                _offDyBoxes[stKey] = tbY;
                PlaceCell(posGrid, tbX, rowIdx, 1);
                PlaceCell(posGrid, tbY, rowIdx, 2);

                string capturedKey = stKey;
                var btnClr = PetUiHelpers.CreatePillButton(
                    "默认",
                    _isLight ? "#E2E8F0" : "#1E293B",
                    _isLight ? "#475569" : "#94A3B8",
                    _isLight ? "#CBD5E1" : "#334155",
                    delegate
                    {
                        _offDxBoxes[capturedKey].Text = "";
                        _offDyBoxes[capturedKey].Text = "";
                    }
                );
                btnClr.FontSize = 10.5;
                btnClr.Padding = new Thickness(7, 2, 7, 2);
                btnClr.Margin = new Thickness(0, 2, 0, 2);
                PlaceCell(posGrid, btnClr, rowIdx, 3);
            }
            sec1.Children.Add(posGrid);

            outer.Children.Add(WrapCard(sec1));

            // Section 2: Appearance, Theme & Opacity
            var secAppear = CreateSection("🎨 外观主题与透明度");

            var themeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            themeRow.Children.Add(new TextBlock
            {
                Text = "外观主题（同步网页端）：",
                Foreground = PetUiHelpers.BrushFromHex(bodyCol),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            });
            _radThemeDark = CreateRadio("🌙 夜间模式", !(_isLight), "PetThemeGroup");
            _radThemeDark.Margin = new Thickness(0, 0, 14, 0);
            _radThemeLight = CreateRadio("☀️ 日间模式", _isLight, "PetThemeGroup");
            themeRow.Children.Add(_radThemeDark);
            themeRow.Children.Add(_radThemeLight);
            secAppear.Children.Add(themeRow);

            secAppear.Children.Add(BuildSliderRow("桌宠大小：", 0.7, 1.4, 0.05, cfg.petScale, out _sldScale, out _lblScaleVal));
            secAppear.Children.Add(BuildSliderRow("猫猫透明度：", 0.25, 1.0, 0.05, cfg.petOpacity, out _sldPetOpacity, out _lblPetOpacityVal));
            secAppear.Children.Add(BuildSliderRow("气泡透明度：", 0.25, 1.0, 0.05, cfg.petBubbleOpacity, out _sldBubbleOpacity, out _lblBubbleOpacityVal));

            RoutedPropertyChangedEventHandler<double> sliderChanged = delegate
            {
                _lblScaleVal.Text = string.Format("{0:0}%", _sldScale.Value * 100);
                _lblPetOpacityVal.Text = string.Format("{0:0}%", _sldPetOpacity.Value * 100);
                _lblBubbleOpacityVal.Text = string.Format("{0:0}%", _sldBubbleOpacity.Value * 100);
                if (_onLivePreview != null)
                {
                    _onLivePreview(_sldScale.Value, _sldPetOpacity.Value, _sldBubbleOpacity.Value);
                }
            };
            _sldScale.ValueChanged += sliderChanged;
            _sldPetOpacity.ValueChanged += sliderChanged;
            _sldBubbleOpacity.ValueChanged += sliderChanged;

            outer.Children.Add(WrapCard(secAppear));

            // Section 3: Pet Behavior & Alerts
            var sec2 = CreateSection("🐱 悬浮层行为与哈气告警");
            _chkAlwaysOnTop = CreateCheck("悬浮层始终置顶（总是显示在最上方）", cfg.petAlwaysOnTop);
            _chkEdgeCling = CreateCheck("靠近屏幕边缘时自动趴在边缘", cfg.petEdgeCling);
            _chkAutoRoam = CreateCheck("允许猫猫闲暇时自由散步与互动", cfg.petAutoRoam);
            _chkClickSound = CreateCheck("单击摸头互动时播放可爱喵声", cfg.petClickSoundEnabled);
            _chkAlertSound = CreateCheck("断网 / 告警时播放猫猫哈气与提示音", cfg.soundEnabled);
            _chkAutoStart = CreateCheck("开机自动启动 Gemini 猫猫桌宠（随 Windows 启动）", cfg.autoStartEnabled);
            sec2.Children.Add(_chkAlwaysOnTop);
            sec2.Children.Add(_chkEdgeCling);
            sec2.Children.Add(_chkAutoRoam);
            sec2.Children.Add(_chkClickSound);
            sec2.Children.Add(_chkAlertSound);
            sec2.Children.Add(_chkAutoStart);

            // Notify Mode
            sec2.Children.Add(new TextBlock
            {
                Text = "告警提示方式：",
                Foreground = PetUiHelpers.BrushFromHex(bodyCol),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 6, 0, 2)
            });
            var modePanel = new StackPanel { Margin = new Thickness(12, 0, 0, 2) };
            _radModePet = CreateRadio("猫猫哈气对话框 + 提示音（替换系统弹窗，推荐）", cfg.notifyMode == "pet" || cfg.notifyMode == "popup" || cfg.notifyMode == "toast", "PetNotifyModeGroup");
            _radModePetToast = CreateRadio("猫猫哈气对话框 + Windows 通知横幅", cfg.notifyMode == "pet_toast" || cfg.notifyMode == "both", "PetNotifyModeGroup");
            _radModeToastOnly = CreateRadio("仅 Windows 通知横幅（不弹出猫猫对话框）", cfg.notifyMode == "toast_only", "PetNotifyModeGroup");
            modePanel.Children.Add(_radModePet);
            modePanel.Children.Add(_radModePetToast);
            modePanel.Children.Add(_radModeToastOnly);
            sec2.Children.Add(modePanel);

            outer.Children.Add(WrapCard(sec2));

            // Footer buttons
            var btnBar = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            var leftBtns = new StackPanel { Orientation = Orientation.Horizontal };
            var btnWeb = PetUiHelpers.CreatePillButton(
                "🌐 打开监控网页",
                _isLight ? "#200284C7" : "#2638BDF8",
                _isLight ? "#0369A1" : "#E0F2FE",
                _isLight ? "#660284C7" : "#6638BDF8",
                delegate { if (_onOpenWeb != null) _onOpenWeb(); }
            );
            btnWeb.Margin = new Thickness(0, 0, 8, 0);
            var btnHiss = PetUiHelpers.CreatePillButton(
                "😾 测试哈气告警",
                _isLight ? "#24D97706" : "#30F59E0B",
                _isLight ? "#B45309" : "#FEF3C7",
                _isLight ? "#66D97706" : "#77F59E0B",
                delegate { if (_onTestHiss != null) _onTestHiss(); }
            );
            leftBtns.Children.Add(btnWeb);
            leftBtns.Children.Add(btnHiss);
            DockPanel.SetDock(leftBtns, Dock.Left);
            btnBar.Children.Add(leftBtns);

            var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var btnCancel = PetUiHelpers.CreatePillButton(
                "关闭",
                _isLight ? "#E2E8F0" : "#1E293B",
                _isLight ? "#334155" : "#CBD5E1",
                _isLight ? "#CBD5E1" : "#475569",
                delegate { Close(); }
            );
            btnCancel.Margin = new Thickness(0, 0, 8, 0);
            var btnSave = PetUiHelpers.CreatePillButton("保存并生效", "#7C3AED", "#FFFFFF", "#A78BFA", delegate
            {
                _saved = true;
                SaveSettings();
                Close();
            });
            rightBtns.Children.Add(btnCancel);
            rightBtns.Children.Add(btnSave);
            btnBar.Children.Add(rightBtns);

            outer.Children.Add(btnBar);
            return outer;
        }

        private Grid BuildSliderRow(string label, double min, double max, double tick, double currentVal, out Slider slider, out TextBlock valLabel)
        {
            var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });

            var sLbl = new TextBlock
            {
                Text = label,
                Foreground = PetUiHelpers.BrushFromHex(_isLight ? "#334155" : "#CBD5E1"),
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(sLbl, 0);
            row.Children.Add(sLbl);

            slider = new Slider
            {
                Minimum = min,
                Maximum = max,
                Value = Math.Max(min, Math.Min(max, currentVal)),
                TickFrequency = tick,
                IsSnapToTickEnabled = true,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 8, 0)
            };
            Grid.SetColumn(slider, 1);
            row.Children.Add(slider);

            valLabel = new TextBlock
            {
                Text = string.Format("{0:0}%", slider.Value * 100),
                Foreground = PetUiHelpers.BrushFromHex(_isLight ? "#7C3AED" : "#A78BFA"),
                FontFamily = new FontFamily("Consolas"),
                FontSize = 12,
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            Grid.SetColumn(valLabel, 2);
            row.Children.Add(valLabel);
            return row;
        }

        private StackPanel CreateSection(string title)
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock
            {
                Text = title,
                FontSize = 12.2,
                FontWeight = FontWeights.Bold,
                Foreground = PetUiHelpers.BrushFromHex(_isLight ? "#6D28D9" : "#C4B5FD"),
                Margin = new Thickness(0, 0, 0, 6)
            });
            return sp;
        }

        private Border WrapCard(UIElement child)
        {
            return new Border
            {
                Background = PetUiHelpers.BrushFromHex(_isLight ? "#FFFFFF" : "#141D35"),
                BorderBrush = PetUiHelpers.BrushFromHex(_isLight ? "#CBD5E1" : "#2A395E"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 9),
                Child = child
            };
        }

        private CheckBox CreateCheck(string text, bool isChecked)
        {
            return new CheckBox
            {
                Content = text,
                IsChecked = isChecked,
                Foreground = PetUiHelpers.BrushFromHex(_isLight ? "#1E293B" : "#E2E8F0"),
                FontSize = 11.8,
                Margin = new Thickness(0, 2.5, 0, 2.5)
            };
        }

        private RadioButton CreateRadio(string text, bool isChecked, string group)
        {
            return new RadioButton
            {
                Content = text,
                IsChecked = isChecked,
                GroupName = group,
                Foreground = PetUiHelpers.BrushFromHex(_isLight ? "#1E293B" : "#E2E8F0"),
                FontSize = 11.8,
                Margin = new Thickness(0, 2, 0, 2)
            };
        }

        private static void PlaceCell(Grid g, UIElement el, int r, int c)
        {
            Grid.SetRow(el, r);
            Grid.SetColumn(el, c);
            g.Children.Add(el);
        }

        private void PopulateProfileCombo(MonitorConfig cfg)
        {
            if (_cmbTargetProfile == null) return;
            _cmbTargetProfile.Items.Clear();
            if (cfg.monitorProfiles == null) return;
            ComboBoxItem selItem = null;
            foreach (var p in cfg.monitorProfiles)
            {
                if (p == null) continue;
                var item = new ComboBoxItem
                {
                    Content = string.Format("{0}  —  {1} [{2}]", p.name, p.target, p.type.ToUpperInvariant()),
                    Tag = p.id,
                    Foreground = Brushes.Black
                };
                _cmbTargetProfile.Items.Add(item);
                if (p.id.Equals(cfg.activeProfileId, StringComparison.OrdinalIgnoreCase)) selItem = item;
            }
            if (selItem != null) _cmbTargetProfile.SelectedItem = selItem;
            else if (_cmbTargetProfile.Items.Count > 0) _cmbTargetProfile.SelectedIndex = 0;
        }

        private void SaveSettings()
        {
            string mode = "pet";
            if (_radModePetToast.IsChecked == true) mode = "pet_toast";
            else if (_radModeToastOnly.IsChecked == true) mode = "toast_only";

            string themeVal = (_radThemeLight.IsChecked == true) ? "light" : "dark";
            string selectedProfileId = null;
            var selProf = _cmbTargetProfile != null ? (_cmbTargetProfile.SelectedItem as ComboBoxItem) : null;
            if (selProf != null && selProf.Tag != null) selectedProfileId = selProf.Tag.ToString();

            var prevCfg = _engine.GetConfigSnapshot();
            bool profileChanged = !string.IsNullOrEmpty(selectedProfileId) && !selectedProfileId.Equals(prevCfg.activeProfileId, StringComparison.OrdinalIgnoreCase);

            var patch = new Dictionary<string, object>();
            patch["petBubbleEnabled"] = (_chkBubbleEnabled.IsChecked == true);
            patch["petBubbleMinimalMode"] = (_chkMinimalMode.IsChecked == true);
            patch["petBubbleShowCpu"] = (_chkShowCpu.IsChecked == true);
            patch["petBubbleShowGpu"] = (_chkShowGpu.IsChecked == true);
            patch["petBubbleShowRam"] = (_chkShowRam.IsChecked == true);
            patch["petBubbleShowGemini"] = (_chkShowGemini.IsChecked == true);
            patch["petBubbleShowApiMs"] = (_chkShowApiMs.IsChecked == true);
            patch["petBubbleShowPingMs"] = (_chkShowPingMs.IsChecked == true);
            patch["petBubbleShowIp"] = (_chkShowIp.IsChecked == true);
            patch["petBubbleShowPassRate"] = (_chkShowPassRate.IsChecked == true);
            patch["petAlwaysOnTop"] = (_chkAlwaysOnTop.IsChecked == true);
            patch["petEdgeCling"] = (_chkEdgeCling.IsChecked == true);
            patch["petAutoRoam"] = (_chkAutoRoam.IsChecked == true);
            patch["petClickSoundEnabled"] = (_chkClickSound.IsChecked == true);
            patch["soundEnabled"] = (_chkAlertSound.IsChecked == true);
            patch["autoStartEnabled"] = (_chkAutoStart.IsChecked == true);
            patch["notifyMode"] = mode;
            patch["theme"] = themeVal;
            patch["petScale"] = Math.Round(_sldScale.Value, 2);
            patch["petOpacity"] = Math.Round(_sldPetOpacity.Value, 2);
            patch["petBubbleOpacity"] = Math.Round(_sldBubbleOpacity.Value, 2);

            // Save per-state relative bubble offsets (blank rows omitted -> fall back to default)
            var offMap = new Dictionary<string, object>();
            foreach (var pair in PosStates)
            {
                string k = pair[0];
                string sx = _offDxBoxes.ContainsKey(k) ? (_offDxBoxes[k].Text ?? "").Trim() : "";
                string sy = _offDyBoxes.ContainsKey(k) ? (_offDyBoxes[k].Text ?? "").Trim() : "";
                int dx, dy;
                if (!string.IsNullOrEmpty(sx) && !string.IsNullOrEmpty(sy) && int.TryParse(sx, out dx) && int.TryParse(sy, out dy))
                {
                    offMap[k] = new Dictionary<string, object> { { "dx", dx }, { "dy", dy } };
                }
            }
            patch["petBubbleOffsets"] = offMap;

            _engine.UpdateConfigPatch(patch, false);
            if (profileChanged)
            {
                _engine.SwitchProfile(selectedProfileId);
            }
        }
    }

    internal class FloatingParticle
    {
        public TextBlock Visual;
        public double X;
        public double Y;
        public double Vx;
        public double Vy;
        public double Life;
        public double MaxLife;
    }

    /// <summary>
    /// Main Gemini Catgirl floating desktop pet window & controller.
    /// </summary>
    internal class GeminiPetWindow : Window
    {
        private readonly MonitorEngine _engine;
        private readonly string _spriteDir;
        private readonly string _dashboardUrl;
        private readonly Action _onRequestExit;

        private readonly Dictionary<string, BitmapImage> _sprites = new Dictionary<string, BitmapImage>(StringComparer.OrdinalIgnoreCase);
        private readonly Canvas _rootCanvas;
        private readonly Image _spriteImage;
        private readonly ScaleTransform _flipScale;
        private readonly RotateTransform _tiltRotate;
        private readonly TranslateTransform _bounceTranslate;
        private readonly List<FloatingParticle> _particles = new List<FloatingParticle>();

        private StatusBubbleWindow _statusBubble;
        private CatDialogWindow _dialogWindow;
        private PetSettingsWindow _settingsWindow;
        private MenuItem _petSwitchProfileMenu;

        private DispatcherTimer _animTimer;
        private DispatcherTimer _dataTimer;
        private readonly Random _rng = new Random();

        private MonitorConfig _cfg;
        private Dictionary<string, object> _lastSnap;

        // Sizing
        private const double BaseSpriteSize = 168.0;
        private const double ParticleHeadroom = 28.0;
        private double _currentSpriteSize = BaseSpriteSize;

        // Interaction & Animation state
        private bool _mouseDown = false;
        private bool _isDragging = false;
        private Point _dragStartScreen;
        private double _dragStartWinLeft;
        private double _dragStartWinTop;
        private double _lastDragScreenX;
        private double _dragTiltVelocity = 0;

        private PetEdgeState _edgeState = PetEdgeState.None;
        private PetEdgeState _edgeBeforeAlert = PetEdgeState.None;
        private bool _isSleeping = false;
        private bool _isWalking = false;
        private int _walkDir = 1; // 1 = right, -1 = left
        private DateTime _walkEndAt = DateTime.MinValue;
        private DateTime _nextAiActionAt = DateTime.Now.AddSeconds(8);

        private string _tempPose = null;
        private DateTime _tempPoseUntil = DateTime.MinValue;
        private DateTime _chatHideAt = DateTime.MinValue;
        private DateTime _alertAutoHideAt = DateTime.MinValue;

        private bool _isHissingAlert = false;
        private bool _hissFrameToggle = false;
        private DateTime _lastHissToggle = DateTime.MinValue;
        private DateTime _lastBlinkAt = DateTime.Now;
        private bool _isBlinking = false;
        private DateTime _lastTopmostPulse = DateTime.MinValue;
        private DateTime _lastClickAt = DateTime.MinValue;
        private int _clickCombo = 0;
        private double _animTime = 0;
        private double _bounceOffset = 0;
        private double _bounceVel = 0;
        private string _currentSpriteKey = "";
        private bool _facingLeft = false;

        private static readonly string[] HappyLines = new string[]
        {
            "喵呜~ 被摸头啦，好舒服 ✨",
            "呼噜呼噜… Gemini 信号满格中！",
            "星光充能完毕，继续为你守望网络~",
            "耳朵痒痒的，不要一直揉啦 >_<",
            "喵！要来看看实时监控详情网页吗？",
            "今天也在乖乖巡检 Gemini 链路哦~"
        };

        public GeminiPetWindow(MonitorEngine engine, string spriteDir, string dashboardUrl, Action onRequestExit)
        {
            _engine = engine;
            _spriteDir = spriteDir;
            _dashboardUrl = dashboardUrl;
            _onRequestExit = onRequestExit;
            _cfg = _engine.GetConfigSnapshot();

            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            Topmost = _cfg.petAlwaysOnTop;
            ResizeMode = ResizeMode.NoResize;

            LoadSprites();

            _rootCanvas = new Canvas { Background = Brushes.Transparent };

            _flipScale = new ScaleTransform(1, 1);
            _tiltRotate = new RotateTransform(0);
            _bounceTranslate = new TranslateTransform(0, 0);
            var tg = new TransformGroup();
            tg.Children.Add(_flipScale);
            tg.Children.Add(_tiltRotate);
            tg.Children.Add(_bounceTranslate);

            _spriteImage = new Image
            {
                Stretch = Stretch.Uniform,
                RenderTransformOrigin = new Point(0.5, 0.72),
                RenderTransform = tg,
                Cursor = Cursors.Hand,
                Effect = new DropShadowEffect
                {
                    Color = Color.FromRgb(12, 16, 36),
                    BlurRadius = 10,
                    ShadowDepth = 2,
                    Opacity = 0.35
                }
            };
            RenderOptions.SetBitmapScalingMode(_spriteImage, BitmapScalingMode.HighQuality);

            _rootCanvas.Children.Add(_spriteImage);
            Content = _rootCanvas;

            ApplyScale(_cfg.petScale);
            Opacity = Math.Max(0.25, Math.Min(1.0, _cfg.petOpacity));
            SetSprite("idle_1", false);

            // Context menu on right-click
            ContextMenu = BuildContextMenu();
            ContextMenuOpening += delegate { RefreshPetProfileSubmenu(); };

            // Mouse interactions on sprite
            _spriteImage.MouseLeftButtonDown += OnSpriteMouseDown;
            MouseMove += OnPetMouseMove;
            MouseLeftButtonUp += OnPetMouseUp;
            LostMouseCapture += delegate
            {
                if (_mouseDown) FinishDragOrClick(false);
            };

            SourceInitialized += delegate
            {
                PetWin32.ApplyToolWindowStyle(this, false);
                PetWin32.EnforceTopmost(this, _cfg.petAlwaysOnTop);
            };

            Loaded += OnPetLoaded;
            Closed += OnPetClosed;

            _engine.ConfigChanged += OnEngineConfigChanged;
            _engine.WakePetRequested += OnEngineWakePetRequested;
        }

        private bool _allowClose = false;
        private double _lastAppliedTilt = 0;
        private double _lastAppliedTx = 0;
        private double _lastAppliedTy = 0;

        public void AllowShutdownClose()
        {
            _allowClose = true;
        }

        public void WakeAndBringFront()
        {
            if (!_cfg.petEnabled)
            {
                var p = new Dictionary<string, object>();
                p["petEnabled"] = true;
                _engine.UpdateConfigPatch(p, true);
                _cfg.petEnabled = true;
            }
            EnsureOnScreen();
            if (!IsVisible) Show();
            if (_statusBubble != null && _cfg.petBubbleEnabled)
            {
                _statusBubble.UpdateMetrics(_lastSnap ?? _engine.GetPetSnapshot(), _cfg);
                if (!_statusBubble.IsVisible) _statusBubble.Show();
            }
            _isSleeping = false;
            _tempPose = "happy_pet";
            _tempPoseUntil = DateTime.Now.AddSeconds(2.5);
            TriggerBounce(-13);
            SpawnParticles(new string[] { "✦", "♥", "✨" }, 6);
            Topmost = _cfg.petAlwaysOnTop;
            PetWin32.EnforceTopmost(this, true);
            if (_statusBubble != null && _statusBubble.IsVisible) PetWin32.EnforceTopmost(_statusBubble, true);
            if (_cfg.petClickSoundEnabled) PetSoundEngine.PlayPetMeow();
            ShowMiniChat("喵呜~ 我已经在这里陪你啦，不用重复启动哦 ✨", 3.6);
            RepositionAuxWindows();
        }

        public void EnsureOnScreen()
        {
            try
            {
                var wa = PetUiHelpers.GetWorkAreaForPointDip(this, Left + Width / 2, Top + Height / 2);
                double minTop = (_edgeState == PetEdgeState.Top) ? (wa.Top - ParticleHeadroom) : wa.Top;
                if (double.IsNaN(Left) || double.IsInfinity(Left) || Left < wa.Left - Width / 2 || Left > wa.Right - Width / 2)
                {
                    Left = wa.Right - Width - 26;
                }
                else
                {
                    Left = Math.Max(wa.Left, Math.Min(wa.Right - Width, Left));
                }
                if (double.IsNaN(Top) || double.IsInfinity(Top) || Top < minTop - Height / 2 || Top > wa.Bottom)
                {
                    Top = wa.Bottom - Height;
                }
                else
                {
                    Top = Math.Max(minTop, Math.Min(wa.Bottom - Height, Top));
                }
            }
            catch { }
        }

        private void OnSystemDisplayOrPowerChanged(object sender, EventArgs e)
        {
            try
            {
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    try
                    {
                        EnsureOnScreen();
                        if (_edgeState != PetEdgeState.None && _cfg.petEdgeCling)
                        {
                            SnapToEdge(_edgeState, false);
                        }
                        if (IsVisible)
                        {
                            PetWin32.EnforceTopmost(this, _cfg.petAlwaysOnTop);
                        }
                        RepositionAuxWindows();
                    }
                    catch { }
                }));
            }
            catch { }
        }

        private void OnEngineWakePetRequested()
        {
            try
            {
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    try { WakeAndBringFront(); } catch { }
                }));
            }
            catch { }
        }

        private void LoadSprites()
        {
            string[] keys = new string[]
            {
                "idle_1", "idle_2", "walk_1", "happy_pet",
                "hiss_1", "hiss_2", "warn_sweat", "checking_lens",
                "edge_left", "edge_right", "edge_top", "edge_bottom"
            };
            foreach (string k in keys)
            {
                string path = System.IO.Path.Combine(_spriteDir, k + ".png");
                if (File.Exists(path))
                {
                    try
                    {
                        var bmp = new BitmapImage();
                        bmp.BeginInit();
                        bmp.CacheOption = BitmapCacheOption.OnLoad;
                        bmp.UriSource = new Uri(path, UriKind.Absolute);
                        bmp.EndInit();
                        bmp.Freeze();
                        _sprites[k] = bmp;
                    }
                    catch { }
                }
            }
        }

        private void ApplyScale(double scale)
        {
            double clamped = Math.Max(0.65, Math.Min(1.5, scale));
            _currentSpriteSize = Math.Round(BaseSpriteSize * clamped);
            Width = _currentSpriteSize;
            Height = _currentSpriteSize + ParticleHeadroom;
            _spriteImage.Width = _currentSpriteSize;
            _spriteImage.Height = _currentSpriteSize;
            Canvas.SetLeft(_spriteImage, 0);
            Canvas.SetTop(_spriteImage, ParticleHeadroom);
        }

        private void OnPetLoaded(object sender, RoutedEventArgs e)
        {
            var wa = PetUiHelpers.GetWorkAreaForPointDip(this, SystemParameters.WorkArea.Right - 100, SystemParameters.WorkArea.Bottom - 100);

            if (_cfg.petPosX >= 0 || _cfg.petPosY >= 0)
            {
                var savedWa = PetUiHelpers.GetWorkAreaForPointDip(this, _cfg.petPosX + Width / 2, _cfg.petPosY + Height / 2);
                Left = Math.Max(savedWa.Left, Math.Min(savedWa.Right - Width, _cfg.petPosX));
                Top = Math.Max(savedWa.Top - ParticleHeadroom, Math.Min(savedWa.Bottom - Height, _cfg.petPosY));
                if (_cfg.petEdgeCling)
                {
                    if (Math.Abs(Left - savedWa.Left) <= 12) _edgeState = PetEdgeState.Left;
                    else if (Math.Abs((savedWa.Right - Width) - Left) <= 12) _edgeState = PetEdgeState.Right;
                    else if (Math.Abs(Top - (savedWa.Top - ParticleHeadroom)) <= 16) _edgeState = PetEdgeState.Top;
                    else if (Math.Abs((savedWa.Bottom - Height) - Top) <= 12) _edgeState = PetEdgeState.Bottom;
                }
            }
            else
            {
                // Default position: perched cozily on bottom-right edge above taskbar
                Left = wa.Right - Width - 26;
                Top = wa.Bottom - Height;
                if (_cfg.petEdgeCling)
                {
                    _edgeState = PetEdgeState.Bottom;
                }
            }

            _statusBubble = new StatusBubbleWindow(
                _engine,
                OpenDashboardWebpage,
                TriggerCheckWithPose,
                OpenSettingsDialog,
                delegate { TogglePersistentBubble(false); },
                ToggleMinimalBubbleMode,
                ToggleLightDarkTheme,
                SaveBubblePosition,
                ResetCurrentStateBubblePosition,
                SwitchTargetProfileFromUi
            );
            _dialogWindow = new CatDialogWindow(
                OpenDashboardWebpage,
                TriggerCheckWithPose,
                DismissAlertDialog,
                SaveDialogPosition,
                ResetCurrentStateDialogPosition
            );

            _lastSnap = _engine.GetPetSnapshot();
            _statusBubble.UpdateMetrics(_lastSnap, _cfg);
            _dialogWindow.ApplyTheme(_cfg.theme == "light", _cfg.petBubbleOpacity);

            if (_cfg.petEnabled && _cfg.petBubbleEnabled)
            {
                _statusBubble.Show();
            }
            RepositionAuxWindows();

            // Greeting mini-bubble on launch
            ShowMiniChat("喵呜~ Gemini 猫猫已就位，帮你盯着网络和性能哦 ✨", 4.5);
            SpawnParticles(new string[] { "✦", "♥", "✧" }, 4);

            // 20 FPS smooth low-CPU animation loop
            _animTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            _animTimer.Tick += OnAnimTick;
            _animTimer.Start();

            // 1s live metrics & status refresh loop
            _dataTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000) };
            _dataTimer.Tick += OnDataTick;
            _dataTimer.Start();

            try
            {
                SystemEvents.DisplaySettingsChanged += OnSystemDisplayOrPowerChanged;
                SystemEvents.PowerModeChanged += OnSystemDisplayOrPowerChanged;
            }
            catch { }

            Closing += delegate(object s, System.ComponentModel.CancelEventArgs ce)
            {
                // Prevent accidental Alt+F4 from leaving a zombie headless process without a pet window
                if (!_allowClose)
                {
                    ce.Cancel = true;
                    HideAll();
                }
            };

            if (!_cfg.petEnabled)
            {
                HideAll();
            }
        }

        private void OnPetClosed(object sender, EventArgs e)
        {
            _engine.ConfigChanged -= OnEngineConfigChanged;
            _engine.WakePetRequested -= OnEngineWakePetRequested;
            try { SystemEvents.DisplaySettingsChanged -= OnSystemDisplayOrPowerChanged; } catch { }
            try { SystemEvents.PowerModeChanged -= OnSystemDisplayOrPowerChanged; } catch { }
            try { if (_animTimer != null) _animTimer.Stop(); } catch { }
            try { if (_dataTimer != null) _dataTimer.Stop(); } catch { }
            try { if (_statusBubble != null) _statusBubble.Close(); } catch { }
            try { if (_dialogWindow != null) _dialogWindow.Close(); } catch { }
            try { if (_settingsWindow != null) _settingsWindow.Close(); } catch { }
        }

        private ContextMenu BuildContextMenu()
        {
            var cm = new ContextMenu();

            AddMenuItem(cm, "🌐 打开检测详情网页", delegate { OpenDashboardWebpage(); });
            AddMenuItem(cm, "🔍 立即检测当前目标", delegate { TriggerCheckWithPose(); });
            _petSwitchProfileMenu = new MenuItem { Header = "🎯 切换检测目标 / IP" };
            cm.Items.Add(_petSwitchProfileMenu);
            cm.Items.Add(new Separator());
            AddMenuItem(cm, "🐟 喂小鱼干 / 摸摸头", delegate { FeedAndPet(); });
            AddMenuItem(cm, "😴 休息趴屏 / 唤醒", delegate { ToggleSleepOrDock(); });
            AddMenuItem(cm, "😾 测试哈气告警弹窗", delegate { _engine.EnqueueTestNotification(); });
            cm.Items.Add(new Separator());
            AddMenuItem(cm, "💬 显示 / 隐藏常驻状态气泡", delegate { TogglePersistentBubble(!_cfg.petBubbleEnabled); });
            AddMenuItem(cm, "✨ 切换极简 / 标准气泡模式", delegate { ToggleMinimalBubbleMode(); });
            AddMenuItem(cm, "📍 恢复当前姿态框默认位置", delegate { ResetCurrentStateBoxPositions(); });
            AddMenuItem(cm, "📍 恢复全部姿态框默认位置", delegate { ResetAllBoxPositions(); });
            AddMenuItem(cm, "🌗 切换日间 / 夜间模式（同步网页）", delegate { ToggleLightDarkTheme(); });
            AddMenuItem(cm, "⚙️ 桌宠、IP 与气泡设置...", delegate { OpenSettingsDialog(); });
            AddMenuItem(cm, "⏸️ 暂停 / 继续监控", delegate
            {
                bool paused = _engine.TogglePause();
                ShowMiniChat(paused ? "监控已暂停，猫猫先打个盹 zZz…" : "恢复监控啦！猫猫立刻开工 ✨", 3.5);
            });
            cm.Items.Add(new Separator());
            AddMenuItem(cm, "🙈 暂时隐藏猫猫（托盘可恢复）", delegate { SetPetVisible(false); });
            AddMenuItem(cm, "🚪 退出监控程序", delegate { if (_onRequestExit != null) _onRequestExit(); });

            return cm;
        }

        private static void AddMenuItem(ContextMenu cm, string header, RoutedEventHandler click)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += click;
            cm.Items.Add(mi);
        }

        private void RefreshPetProfileSubmenu()
        {
            if (_petSwitchProfileMenu == null || _engine == null) return;
            _petSwitchProfileMenu.Items.Clear();
            var cfg = _engine.GetConfigSnapshot();
            if (cfg.monitorProfiles == null) return;
            foreach (var prof in cfg.monitorProfiles)
            {
                if (prof == null) continue;
                string pid = prof.id;
                bool isAct = pid.Equals(cfg.activeProfileId, StringComparison.OrdinalIgnoreCase);
                string tag = prof.type == "gemini" ? "Gemini" : prof.type.ToUpperInvariant();
                var item = new MenuItem
                {
                    Header = string.Format("{0}{1}  [{2}]", isAct ? "✓ " : "    ", prof.name, tag),
                    FontWeight = isAct ? FontWeights.Bold : FontWeights.Normal
                };
                item.Click += delegate { SwitchTargetProfileFromUi(pid); };
                _petSwitchProfileMenu.Items.Add(item);
            }
        }

        private void SwitchTargetProfileFromUi(string profileId)
        {
            var updated = _engine.SwitchProfile(profileId);
            var active = MonitorEngine.GetActiveProfile(updated);
            _isSleeping = false;
            _isWalking = false;
            _isHissingAlert = false;
            _tempPose = "checking_lens";
            _tempPoseUntil = DateTime.Now.AddSeconds(2.6);
            TriggerBounce(-10);
            ShowMiniChat(string.Format("🎯 已切换监控目标：{0}（{1}）", active.name, active.target), 3.4);
        }

        private string GetCurrentStateKey()
        {
            if (_edgeState == PetEdgeState.Top) return "top";
            if (_edgeState == PetEdgeState.Bottom) return "bottom";
            if (_edgeState == PetEdgeState.Left) return "left";
            if (_edgeState == PetEdgeState.Right) return "right";
            return "float";
        }

        private static string GetStateDisplayName(string stateKey)
        {
            if (stateKey == "top") return "上贴边";
            if (stateKey == "bottom") return "下贴边";
            if (stateKey == "left") return "左贴边";
            if (stateKey == "right") return "右贴边";
            return "悬浮";
        }

        private void SaveBubblePosition(double bubbleLeft, double bubbleTop)
        {
            string stKey = GetCurrentStateKey();
            int dx = (int)Math.Round(bubbleLeft - Left);
            int dy = (int)Math.Round(bubbleTop - Top);
            if (_cfg.petBubbleOffsets == null) _cfg.petBubbleOffsets = new Dictionary<string, RelativeOffset>(StringComparer.OrdinalIgnoreCase);
            _cfg.petBubbleOffsets[stKey] = new RelativeOffset { dx = dx, dy = dy };
            _engine.SetBoxRelativeOffset("bubble", stKey, dx, dy);
        }

        private void SaveDialogPosition(double dlgLeft, double dlgTop)
        {
            string stKey = GetCurrentStateKey();
            int dx = (int)Math.Round(dlgLeft - Left);
            int dy = (int)Math.Round(dlgTop - Top);
            if (_cfg.petDialogOffsets == null) _cfg.petDialogOffsets = new Dictionary<string, RelativeOffset>(StringComparer.OrdinalIgnoreCase);
            _cfg.petDialogOffsets[stKey] = new RelativeOffset { dx = dx, dy = dy };
            _engine.SetBoxRelativeOffset("dialog", stKey, dx, dy);
        }

        private void ResetCurrentStateBubblePosition()
        {
            string stKey = GetCurrentStateKey();
            _engine.ResetBoxPositions("bubble", stKey);
            ShowMiniChat(string.Format("📍 「{0}」气泡已恢复默认相对位置~", GetStateDisplayName(stKey)), 2.6);
        }

        private void ResetCurrentStateDialogPosition()
        {
            string stKey = GetCurrentStateKey();
            _engine.ResetBoxPositions("dialog", stKey);
        }

        private void ResetCurrentStateBoxPositions()
        {
            string stKey = GetCurrentStateKey();
            _engine.ResetBoxPositions("all", stKey);
            ShowMiniChat(string.Format("📍 「{0}」气泡与对话框已恢复默认位置~", GetStateDisplayName(stKey)), 2.6);
        }

        private void ResetAllBoxPositions()
        {
            _engine.ResetBoxPositions("all", "all");
            ShowMiniChat("📍 全部 5 种姿态（上/下/左/右/悬浮）均已恢复默认位置~", 2.8);
        }

        private void OnEngineConfigChanged(MonitorConfig updated)
        {
            Dispatcher.BeginInvoke(new Action(delegate
            {
                bool scaleChanged = Math.Abs(updated.petScale - _cfg.petScale) > 0.01;
                _cfg = updated;
                Topmost = _cfg.petAlwaysOnTop;
                Opacity = Math.Max(0.25, Math.Min(1.0, _cfg.petOpacity));
                PetWin32.EnforceTopmost(this, _cfg.petAlwaysOnTop);

                if (scaleChanged)
                {
                    ApplyScale(_cfg.petScale);
                    if (_edgeState != PetEdgeState.None) SnapToEdge(_edgeState, false);
                }

                if (!_cfg.petEdgeCling && _edgeState != PetEdgeState.None)
                {
                    _edgeState = PetEdgeState.None;
                }

                if (_statusBubble != null)
                {
                    _statusBubble.Topmost = _cfg.petAlwaysOnTop;
                    if (_cfg.petEnabled && _cfg.petBubbleEnabled && IsVisible)
                    {
                        if (!_statusBubble.IsVisible) _statusBubble.Show();
                        _statusBubble.UpdateMetrics(_lastSnap ?? _engine.GetPetSnapshot(), _cfg);
                    }
                    else
                    {
                        if (_statusBubble.IsVisible) _statusBubble.Hide();
                    }
                }

                if (_dialogWindow != null)
                {
                    _dialogWindow.Topmost = true;
                    _dialogWindow.ApplyTheme(_cfg.theme == "light", _cfg.petBubbleOpacity);
                }

                if (_cfg.petEnabled && !IsVisible)
                {
                    Show();
                }
                else if (!_cfg.petEnabled && IsVisible)
                {
                    HideAll();
                }
                RepositionAuxWindows();
            }));
        }

        public void SetPetVisible(bool visible)
        {
            Dispatcher.BeginInvoke(new Action(delegate
            {
                if (visible)
                {
                    if (!IsVisible) Show();
                    if (_statusBubble != null && _cfg.petBubbleEnabled && !_statusBubble.IsVisible) _statusBubble.Show();
                    PetWin32.EnforceTopmost(this, _cfg.petAlwaysOnTop);
                    RepositionAuxWindows();
                }
                else
                {
                    HideAll();
                }
            }));
        }

        private void HideAll()
        {
            if (IsVisible) Hide();
            if (_statusBubble != null && _statusBubble.IsVisible) _statusBubble.Hide();
            if (_dialogWindow != null && _dialogWindow.IsVisible) _dialogWindow.Hide();
        }

        public void OpenSettingsDialog()
        {
            Dispatcher.BeginInvoke(new Action(delegate
            {
                if (_settingsWindow != null && _settingsWindow.IsVisible)
                {
                    _settingsWindow.Activate();
                    return;
                }
                string iconPath = System.IO.Path.Combine(_spriteDir, "gemini_cat.ico");
                _settingsWindow = new PetSettingsWindow(_engine, iconPath, GetCurrentStateKey(), OpenDashboardWebpage, delegate
                {
                    _engine.EnqueueTestNotification();
                }, ApplyLiveAppearancePreview);
                _settingsWindow.Closed += delegate { _settingsWindow = null; };
                _settingsWindow.Show();
                _settingsWindow.Activate();
            }));
        }

        private void ApplyLiveAppearancePreview(double scale, double petOpacity, double bubbleOpacity)
        {
            ApplyScale(scale);
            Opacity = Math.Max(0.25, Math.Min(1.0, petOpacity));
            if (_statusBubble != null) _statusBubble.Opacity = Math.Max(0.25, Math.Min(1.0, bubbleOpacity));
            if (_edgeState != PetEdgeState.None) SnapToEdge(_edgeState, false);
            RepositionAuxWindows();
        }

        public void TogglePersistentBubble(bool enable)
        {
            var patch = new Dictionary<string, object>();
            patch["petBubbleEnabled"] = enable;
            _engine.UpdateConfigPatch(patch, true);
        }

        public void ToggleMinimalBubbleMode()
        {
            var patch = new Dictionary<string, object>();
            patch["petBubbleMinimalMode"] = !_cfg.petBubbleMinimalMode;
            patch["petBubbleEnabled"] = true;
            _engine.UpdateConfigPatch(patch, true);
        }

        public void ToggleLightDarkTheme()
        {
            var patch = new Dictionary<string, object>();
            patch["theme"] = (_cfg.theme == "light") ? "dark" : "light";
            _engine.UpdateConfigPatch(patch, true);
        }

        public void OpenDashboardWebpage()
        {
            try
            {
                Process.Start(new ProcessStartInfo(_dashboardUrl) { UseShellExecute = true });
            }
            catch { }
        }

        private void TriggerCheckWithPose()
        {
            _engine.TriggerCheckNow(false);
            _isSleeping = false;
            _isWalking = false;
            _tempPose = "checking_lens";
            _tempPoseUntil = DateTime.Now.AddSeconds(2.6);
            TriggerBounce(-10);
            if (!_isHissingAlert)
            {
                ShowMiniChat("🔍 拿出放大镜，正在探测 Gemini 链路...", 2.6);
            }
        }

        private void FeedAndPet()
        {
            _isSleeping = false;
            _isWalking = false;
            _isHissingAlert = false;
            _tempPose = "happy_pet";
            _tempPoseUntil = DateTime.Now.AddSeconds(3.0);
            TriggerBounce(-14);
            SpawnParticles(new string[] { "♥", "✦", "🐟", "✨" }, 7);
            if (_cfg.petClickSoundEnabled) PetSoundEngine.PlayPetMeow();
            ShowMiniChat("哇！是香喷喷的小鱼干！谢谢投喂喵~ ♥", 3.5);
        }

        private void ToggleSleepOrDock()
        {
            if (_isSleeping)
            {
                _isSleeping = false;
                _tempPose = "idle_2";
                _tempPoseUntil = DateTime.Now.AddSeconds(1.2);
                TriggerBounce(-9);
                ShowMiniChat("伸个懒腰~ 猫猫醒来啦！✨", 2.8);
            }
            else
            {
                _isSleeping = true;
                _isWalking = false;
                if (_cfg.petEdgeCling)
                {
                    SnapToEdge(PetEdgeState.Bottom, true);
                }
                ShowMiniChat("趴在边缘打个小盹… 有异常我立刻哈气叫你 zZz", 3.2);
            }
        }

        /// <summary>
        /// Replaces Windows system popups with Gemini Catgirl's hissing alert dialog + sound!
        /// </summary>
        public void ShowCatAlert(AlertEvent alert)
        {
            if (alert == null) return;
            Dispatcher.BeginInvoke(new Action(delegate
            {
                // Make sure pet is visible when alerting!
                if (!IsVisible) Show();
                _isSleeping = false;
                _isWalking = false;

                bool isError = (alert.level == "error");
                bool isWarn = (alert.level == "warning");
                bool isSuccess = (alert.level == "success");

                if (isError || isWarn)
                {
                    _isHissingAlert = true;
                    _hissFrameToggle = false;
                    _lastHissToggle = DateTime.Now;
                    _alertAutoHideAt = DateTime.MinValue; // Stays visible until dismissed or recovered

                    // If tucked tightly on Left/Right/Top edge, shift slightly inward so full hissing body shines
                    _edgeBeforeAlert = _edgeState;
                    if (_edgeState == PetEdgeState.Left || _edgeState == PetEdgeState.Right || _edgeState == PetEdgeState.Top)
                    {
                        var wa = PetUiHelpers.GetWorkAreaForPointDip(this, Left + Width / 2, Top + Height / 2);
                        if (_edgeState == PetEdgeState.Left) Left = wa.Left + 18;
                        else if (_edgeState == PetEdgeState.Right) Left = wa.Right - Width - 18;
                        else if (_edgeState == PetEdgeState.Top) Top = wa.Top + 18;
                        _edgeState = PetEdgeState.None;
                    }

                    TriggerBounce(-15);
                    SpawnParticles(new string[] { "💢", "⚡", "!" }, 6);

                    if (alert.playSound)
                    {
                        if (isError) PetSoundEngine.PlayHissAlert();
                        else PetSoundEngine.PlayWarning();
                    }
                }
                else if (isSuccess)
                {
                    _isHissingAlert = false;
                    _tempPose = "happy_pet";
                    _tempPoseUntil = DateTime.Now.AddSeconds(4.5);
                    _alertAutoHideAt = DateTime.Now.AddSeconds(14);
                    TriggerBounce(-14);
                    SpawnParticles(new string[] { "✨", "♥", "✦" }, 8);

                    if (alert.playSound)
                    {
                        PetSoundEngine.PlayRecovery();
                    }
                }
                else
                {
                    _alertAutoHideAt = DateTime.Now.AddSeconds(10);
                    if (alert.playSound) PetSoundEngine.PlayWarning();
                }

                if (_dialogWindow != null)
                {
                    _dialogWindow.Opacity = Math.Max(0.86, _cfg.petBubbleOpacity);
                    _dialogWindow.ShowAlert(alert.level, alert.title, alert.message, alert.timestamp, _cfg.theme == "light");
                    if (!_dialogWindow.IsVisible) _dialogWindow.Show();
                    PetWin32.EnforceTopmost(_dialogWindow, true);
                }

                PetWin32.EnforceTopmost(this, true);
                RepositionAuxWindows();
            }));
        }

        private void DismissAlertDialog()
        {
            bool wasHissing = _isHissingAlert;
            _isHissingAlert = false;
            _alertAutoHideAt = DateTime.MinValue;
            if (_dialogWindow != null && _dialogWindow.IsVisible)
            {
                _dialogWindow.Hide();
            }
            if (wasHissing)
            {
                _tempPose = "idle_2";
                _tempPoseUntil = DateTime.Now.AddSeconds(1.8);
                SpawnParticles(new string[] { "♥", "✦" }, 3);
                if (_edgeBeforeAlert != PetEdgeState.None && _cfg.petEdgeCling)
                {
                    SnapToEdge(_edgeBeforeAlert, false);
                    _edgeBeforeAlert = PetEdgeState.None;
                }
                ShowMiniChat("呼~ 收起爪爪，继续帮你盯着网络~", 2.6);
            }
            RepositionAuxWindows();
        }

        private void ShowMiniChat(string text, double seconds)
        {
            if (_dialogWindow == null) return;
            // Do not overwrite an active urgent alert dialog with casual chatter
            if (_dialogWindow.IsVisible && _dialogWindow.IsAlertMode) return;

            _dialogWindow.Opacity = Math.Max(0.30, _cfg.petBubbleOpacity);
            _dialogWindow.ShowChat(text, _cfg.theme == "light");
            if (!_dialogWindow.IsVisible) _dialogWindow.Show();
            PetWin32.EnforceTopmost(_dialogWindow, _cfg.petAlwaysOnTop);
            _chatHideAt = DateTime.Now.AddSeconds(seconds);
            RepositionAuxWindows();
        }

        private void OnSpriteMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left) return;
            _mouseDown = true;
            _isDragging = false;
            _dragStartScreen = PointToScreen(e.GetPosition(this));
            _lastDragScreenX = _dragStartScreen.X;
            _dragStartWinLeft = Left;
            _dragStartWinTop = Top;
            CaptureMouse();
            e.Handled = true;
        }

        private void OnPetMouseMove(object sender, MouseEventArgs e)
        {
            if (!_mouseDown) return;
            Point curScreen = PointToScreen(e.GetPosition(this));
            double dxPx = curScreen.X - _dragStartScreen.X;
            double dyPx = curScreen.Y - _dragStartScreen.Y;

            if (!_isDragging && (Math.Abs(dxPx) > 5 || Math.Abs(dyPx) > 5))
            {
                _isDragging = true;
                _isWalking = false;
                _isSleeping = false;
                _edgeState = PetEdgeState.None;
            }

            if (_isDragging)
            {
                double scaleX = 1.0, scaleY = 1.0;
                var src = PresentationSource.FromVisual(this);
                if (src != null && src.CompositionTarget != null)
                {
                    scaleX = src.CompositionTarget.TransformToDevice.M11;
                    scaleY = src.CompositionTarget.TransformToDevice.M22;
                }

                Left = _dragStartWinLeft + dxPx / scaleX;
                Top = _dragStartWinTop + dyPx / scaleY;

                double vx = (curScreen.X - _lastDragScreenX) / scaleX;
                _dragTiltVelocity = Math.Max(-18, Math.Min(18, vx * 1.1));
                _lastDragScreenX = curScreen.X;

                RepositionAuxWindows();
            }
        }

        private void OnPetMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!_mouseDown) return;
            FinishDragOrClick(true);
            e.Handled = true;
        }

        private void FinishDragOrClick(bool allowClickAction)
        {
            bool wasDragging = _isDragging;
            _mouseDown = false;
            _isDragging = false;
            _dragTiltVelocity = 0;
            if (IsMouseCaptured) ReleaseMouseCapture();

            if (wasDragging)
            {
                // Clamp within current monitor and detect screen-edge clinging!
                var wa = PetUiHelpers.GetWorkAreaForPointDip(this, Left + Width / 2, Top + Height / 2);
                Left = Math.Max(wa.Left, Math.Min(wa.Right - Width, Left));
                Top = Math.Max(wa.Top, Math.Min(wa.Bottom - Height, Top));

                if (_cfg.petEdgeCling && !_isHissingAlert)
                {
                    const double snapDist = 42.0;
                    double dLeft = Left - wa.Left;
                    double dRight = (wa.Right - Width) - Left;
                    double dTop = Top - wa.Top;
                    double dBottom = (wa.Bottom - Height) - Top;

                    double minD = Math.Min(Math.Min(dLeft, dRight), Math.Min(dTop, dBottom));
                    if (minD <= snapDist)
                    {
                        if (minD == dLeft) SnapToEdge(PetEdgeState.Left, true);
                        else if (minD == dRight) SnapToEdge(PetEdgeState.Right, true);
                        else if (minD == dTop) SnapToEdge(PetEdgeState.Top, true);
                        else SnapToEdge(PetEdgeState.Bottom, true);
                    }
                    else
                    {
                        _edgeState = PetEdgeState.None;
                        TriggerBounce(-8);
                    }
                }
                else
                {
                    TriggerBounce(-8);
                }

                SavePositionSilent();
                RepositionAuxWindows();
            }
            else if (allowClickAction)
            {
                OnPetSingleClick();
            }
        }

        private void SnapToEdge(PetEdgeState edge, bool announce)
        {
            var wa = PetUiHelpers.GetWorkAreaForPointDip(this, Left + Width / 2, Top + Height / 2);
            _edgeState = edge;
            _isWalking = false;

            if (edge == PetEdgeState.Left)
            {
                Left = wa.Left;
                Top = Math.Max(wa.Top, Math.Min(wa.Bottom - Height, Top));
                if (announce) ShowMiniChat("扒住左边缘！暗中观察你工作 👀", 2.8);
            }
            else if (edge == PetEdgeState.Right)
            {
                Left = wa.Right - Width;
                Top = Math.Max(wa.Top, Math.Min(wa.Bottom - Height, Top));
                if (announce) ShowMiniChat("扒住右边缘啦，贴边不挡视线~ ✨", 2.8);
            }
            else if (edge == PetEdgeState.Top)
            {
                Top = wa.Top - ParticleHeadroom;
                Left = Math.Max(wa.Left, Math.Min(wa.Right - Width, Left));
                if (announce) ShowMiniChat("挂在屏幕顶部荡秋千~ 🐾", 2.8);
            }
            else if (edge == PetEdgeState.Bottom)
            {
                Top = wa.Bottom - Height;
                Left = Math.Max(wa.Left, Math.Min(wa.Right - Width, Left));
                if (announce) ShowMiniChat("趴在任务栏上歇一会儿，真舒服~", 2.8);
            }
            RepositionAuxWindows();
        }

        private void SavePositionSilent()
        {
            try
            {
                var patch = new Dictionary<string, object>();
                patch["petPosX"] = (int)Math.Round(Left);
                patch["petPosY"] = (int)Math.Round(Top);
                _engine.UpdateConfigPatch(patch, true);
            }
            catch { }
        }

        private void OnPetSingleClick()
        {
            DateTime now = DateTime.Now;
            if ((now - _lastClickAt).TotalSeconds < 1.8) _clickCombo++;
            else _clickCombo = 1;
            _lastClickAt = now;

            // Clicking while hissing alert is active opens / emphasizes the alert dialog or calms after rapid pet
            if (_isHissingAlert)
            {
                TriggerBounce(-12);
                SpawnParticles(new string[] { "💢", "⚡" }, 4);
                if (_cfg.soundEnabled) PetSoundEngine.PlayHissAlert();
                if (_dialogWindow != null && !_dialogWindow.IsVisible) _dialogWindow.Show();
                return;
            }

            _isSleeping = false;
            _isWalking = false;

            // Fun easter egg: rapid 5+ pokes triggers playful tsundere mini-hiss!
            if (_clickCombo >= 5)
            {
                _clickCombo = 0;
                _tempPose = "hiss_1";
                _tempPoseUntil = now.AddSeconds(2.0);
                TriggerBounce(-14);
                SpawnParticles(new string[] { "💢", "!" }, 5);
                if (_cfg.petClickSoundEnabled) PetSoundEngine.PlayHissAlert();
                ShowMiniChat("嘶哈！连戳这么多下，猫猫要炸毛啦！>_<", 2.8);
                return;
            }

            // Standard delightful click interaction
            _tempPose = (_clickCombo % 3 == 0) ? "checking_lens" : "happy_pet";
            _tempPoseUntil = now.AddSeconds(2.2);
            TriggerBounce(-12);
            SpawnParticles(new string[] { "♥", "✦", "♪", "✧" }, 5);

            if (_cfg.petClickSoundEnabled)
            {
                PetSoundEngine.PlayPetMeow();
            }

            string line = PickContextualClickLine();
            ShowMiniChat(line, 3.2);
        }

        private string PickContextualClickLine()
        {
            if (_lastSnap != null)
            {
                double cpu = Convert.ToDouble(_lastSnap["cpuPercent"]);
                double gpu = Convert.ToDouble(_lastSnap["gpuPercent"]);
                string st = Convert.ToString(_lastSnap["status"]);
                long apiMs = Convert.ToInt64(_lastSnap["apiMs"]);
                string targetName = _lastSnap.ContainsKey("activeTargetName") ? Convert.ToString(_lastSnap["activeTargetName"]) : "Gemini";

                if (st == "down") return string.Format("呜… {0} 连不上啦，快点「打开网页」看看原因吧！", targetName);
                if (st == "degraded") return "网络好像有点轻微波动，猫猫正在紧盯重试中…";
                if (cpu >= 82) return string.Format("CPU 都 {0:0}% 啦！电脑热乎乎的可以烤猫猫了 🔥", cpu);
                if (gpu >= 82) return string.Format("GPU 飙到 {0:0}% 咯！在跑大模型还是打游戏呀？✨", gpu);
                if (apiMs > 0 && _rng.Next(3) == 0)
                {
                    return string.Format("{0} 仅 {1}ms，顺畅得像丝绸一样喵~ ✨", targetName, apiMs);
                }
            }
            return HappyLines[_rng.Next(HappyLines.Length)];
        }

        private void TriggerBounce(double initialVel)
        {
            _bounceVel = initialVel;
        }

        private void SpawnParticles(string[] glyphs, int count)
        {
            string[] colors = new string[] { "#F472B6", "#C084FC", "#38BDF8", "#FBBF24", "#FB7185" };
            for (int i = 0; i < count; i++)
            {
                string g = glyphs[_rng.Next(glyphs.Length)];
                var tb = new TextBlock
                {
                    Text = g,
                    FontSize = 13 + _rng.Next(6),
                    FontWeight = FontWeights.Bold,
                    Foreground = PetUiHelpers.BrushFromHex(colors[_rng.Next(colors.Length)]),
                    IsHitTestVisible = false
                };
                double px = Width * 0.25 + _rng.NextDouble() * Width * 0.5;
                double py = ParticleHeadroom + 8 + _rng.NextDouble() * 26;
                Canvas.SetLeft(tb, px);
                Canvas.SetTop(tb, py);
                _rootCanvas.Children.Add(tb);

                _particles.Add(new FloatingParticle
                {
                    Visual = tb,
                    X = px,
                    Y = py,
                    Vx = (_rng.NextDouble() - 0.5) * 1.4,
                    Vy = -(1.1 + _rng.NextDouble() * 1.3),
                    Life = 0,
                    MaxLife = 0.85 + _rng.NextDouble() * 0.55
                });
            }
        }

        private void OnDataTick(object sender, EventArgs e)
        {
            try
            {
                if (!_engine.IsRunning) return;
                _lastSnap = _engine.GetPetSnapshot();

                if (_statusBubble != null && _cfg.petEnabled && _cfg.petBubbleEnabled && IsVisible)
                {
                    _statusBubble.UpdateMetrics(_lastSnap, _cfg);
                    if (!_statusBubble.IsVisible) _statusBubble.Show();
                    RepositionAuxWindows();
                }

                // Re-assert always-on-top periodically so taskbar / fullscreen transitions never bury the overlay
                if (_cfg.petAlwaysOnTop && (DateTime.Now - _lastTopmostPulse).TotalSeconds >= 4)
                {
                    _lastTopmostPulse = DateTime.Now;
                    if (IsVisible) PetWin32.EnforceTopmost(this, true);
                    if (_statusBubble != null && _statusBubble.IsVisible) PetWin32.EnforceTopmost(_statusBubble, true);
                    if (_dialogWindow != null && _dialogWindow.IsVisible) PetWin32.EnforceTopmost(_dialogWindow, true);
                }
            }
            catch { }
        }

        private void OnAnimTick(object sender, EventArgs e)
        {
            try
            {
                if (!IsVisible) return;
                DateTime now = DateTime.Now;
                _animTime += 0.05;

            // Auto-hide casual chat bubble or recovery alert after timer
            if (_dialogWindow != null && _dialogWindow.IsVisible)
            {
                if (!_dialogWindow.IsAlertMode && _chatHideAt != DateTime.MinValue && now >= _chatHideAt)
                {
                    _dialogWindow.Hide();
                    _chatHideAt = DateTime.MinValue;
                }
                else if (_dialogWindow.IsAlertMode && _alertAutoHideAt != DateTime.MinValue && now >= _alertAutoHideAt)
                {
                    _dialogWindow.Hide();
                    _alertAutoHideAt = DateTime.MinValue;
                }
            }

            // Update particles
            for (int i = _particles.Count - 1; i >= 0; i--)
            {
                var p = _particles[i];
                p.Life += 0.05;
                if (p.Life >= p.MaxLife)
                {
                    _rootCanvas.Children.Remove(p.Visual);
                    _particles.RemoveAt(i);
                    continue;
                }
                p.X += p.Vx;
                p.Y += p.Vy;
                p.Vy *= 0.96;
                Canvas.SetLeft(p.Visual, p.X);
                Canvas.SetTop(p.Visual, p.Y);
                p.Visual.Opacity = Math.Max(0, 1.0 - (p.Life / p.MaxLife));
            }

            // Sleep zZz particle pulse
            if (_isSleeping && !_isDragging && !_isHissingAlert && _rng.Next(45) == 0)
            {
                SpawnParticles(new string[] { "Z", "z" }, 1);
            }

            // Bounce physics
            if (Math.Abs(_bounceOffset) > 0.1 || Math.Abs(_bounceVel) > 0.1)
            {
                _bounceOffset += _bounceVel;
                _bounceVel += 1.65; // Gravity
                if (_bounceOffset > 0)
                {
                    _bounceOffset = 0;
                    _bounceVel = 0;
                }
            }

            // Autonomous roaming & blinking when free on desktop
            if (!_isDragging && !_isHissingAlert && !_isSleeping && _tempPose == null)
            {
                // Natural occasional blink
                if (!_isBlinking && (now - _lastBlinkAt).TotalSeconds > 3.6 + (_rng.NextDouble() * 2.5))
                {
                    _isBlinking = true;
                    _lastBlinkAt = now;
                }
                else if (_isBlinking && (now - _lastBlinkAt).TotalMilliseconds > 260)
                {
                    _isBlinking = false;
                    _lastBlinkAt = now;
                }

                // Autonomous short walk if enabled & not clinging to an edge
                if (_cfg.petAutoRoam && _edgeState == PetEdgeState.None)
                {
                    if (_isWalking)
                    {
                        var wa = PetUiHelpers.GetWorkAreaForPointDip(this, Left + Width / 2, Top + Height / 2);
                        double nextLeft = Left + _walkDir * 1.45;
                        if (nextLeft <= wa.Left + 2)
                        {
                            Left = wa.Left;
                            _isWalking = false;
                            if (_cfg.petEdgeCling) SnapToEdge(PetEdgeState.Left, false);
                        }
                        else if (nextLeft >= wa.Right - Width - 2)
                        {
                            Left = wa.Right - Width;
                            _isWalking = false;
                            if (_cfg.petEdgeCling) SnapToEdge(PetEdgeState.Right, false);
                        }
                        else
                        {
                            Left = nextLeft;
                        }
                        RepositionAuxWindows();

                        if (now >= _walkEndAt)
                        {
                            _isWalking = false;
                            _nextAiActionAt = now.AddSeconds(12 + _rng.Next(14));
                        }
                    }
                    else if (now >= _nextAiActionAt)
                    {
                        int roll = _rng.Next(10);
                        if (roll < 5)
                        {
                            _isWalking = true;
                            _walkDir = _rng.Next(2) == 0 ? 1 : -1;
                            _walkEndAt = now.AddSeconds(2.2 + _rng.NextDouble() * 2.4);
                        }
                        else
                        {
                            _nextAiActionAt = now.AddSeconds(10 + _rng.Next(12));
                        }
                    }
                }
            }

            // Clear expired temporary pose
            if (_tempPose != null && now >= _tempPoseUntil)
            {
                _tempPose = null;
            }

            // Determine active sprite & micro-transforms
            string desiredSprite = "idle_1";
            bool flipLeft = false;
            double tiltDeg = 0;
            double breathY = Math.Sin(_animTime * 2.8) * 1.8;
            double shakeX = 0;

            string netStatus = (_lastSnap != null) ? Convert.ToString(_lastSnap["status"]) : "checking";
            bool isChecking = (_lastSnap != null) && Convert.ToBoolean(_lastSnap["checking"]);

            if (_isDragging)
            {
                desiredSprite = "edge_top";
                tiltDeg = _dragTiltVelocity;
                _dragTiltVelocity *= 0.82;
                breathY = 0;
            }
            else if (_isHissingAlert)
            {
                if ((now - _lastHissToggle).TotalMilliseconds >= 260)
                {
                    _hissFrameToggle = !_hissFrameToggle;
                    _lastHissToggle = now;
                }
                desiredSprite = _hissFrameToggle ? "hiss_2" : "hiss_1";
                // Energetic bristling tremble!
                shakeX = Math.Sin(_animTime * 42.0) * 2.6;
                breathY = Math.Abs(Math.Sin(_animTime * 14.0)) * -3.5;
                tiltDeg = Math.Sin(_animTime * 26.0) * 3.0;
            }
            else if (_tempPose != null)
            {
                desiredSprite = _tempPose;
                if (_tempPose == "hiss_1")
                {
                    shakeX = Math.Sin(_animTime * 38.0) * 2.2;
                    tiltDeg = Math.Sin(_animTime * 20.0) * 2.5;
                }
                else
                {
                    tiltDeg = Math.Sin(_animTime * 5.0) * 2.2;
                }
            }
            else if (_isSleeping)
            {
                desiredSprite = "edge_bottom";
                breathY = Math.Sin(_animTime * 1.6) * 1.2;
            }
            else if (_edgeState != PetEdgeState.None)
            {
                if (_edgeState == PetEdgeState.Left) desiredSprite = "edge_left";
                else if (_edgeState == PetEdgeState.Right) desiredSprite = "edge_right";
                else if (_edgeState == PetEdgeState.Top) desiredSprite = "edge_top";
                else desiredSprite = "edge_bottom";
                breathY = (_edgeState == PetEdgeState.Left || _edgeState == PetEdgeState.Right)
                    ? Math.Sin(_animTime * 2.2) * 1.5
                    : Math.Sin(_animTime * 2.2) * 1.0;
                tiltDeg = (_edgeState == PetEdgeState.Top) ? Math.Sin(_animTime * 2.5) * 3.2 : 0;
            }
            else if (_isWalking)
            {
                desiredSprite = "walk_1";
                flipLeft = (_walkDir < 0);
                breathY = Math.Abs(Math.Sin(_animTime * 11.0)) * -5.0;
                tiltDeg = Math.Sin(_animTime * 11.0) * 3.5;
            }
            else if (netStatus == "down")
            {
                desiredSprite = "hiss_1";
                shakeX = Math.Sin(_animTime * 20.0) * 1.2;
            }
            else if (netStatus == "degraded")
            {
                desiredSprite = "warn_sweat";
                tiltDeg = Math.Sin(_animTime * 3.2) * 1.8;
            }
            else if (isChecking)
            {
                desiredSprite = "checking_lens";
            }
            else
            {
                desiredSprite = _isBlinking ? "idle_2" : "idle_1";
            }

            SetSprite(desiredSprite, flipLeft);
            if (Math.Abs(tiltDeg - _lastAppliedTilt) > 0.15)
            {
                _tiltRotate.Angle = tiltDeg;
                _lastAppliedTilt = tiltDeg;
            }
            double finalTy = _bounceOffset + breathY;
            if (Math.Abs(shakeX - _lastAppliedTx) > 0.15)
            {
                _bounceTranslate.X = shakeX;
                _lastAppliedTx = shakeX;
            }
            if (Math.Abs(finalTy - _lastAppliedTy) > 0.15)
            {
                _bounceTranslate.Y = finalTy;
                _lastAppliedTy = finalTy;
            }
            }
            catch { }
        }

        private void SetSprite(string key, bool flipLeft)
        {
            if (_currentSpriteKey != key)
            {
                BitmapImage img;
                if (_sprites.TryGetValue(key, out img) || _sprites.TryGetValue("idle_1", out img))
                {
                    _spriteImage.Source = img;
                    _currentSpriteKey = key;
                }
            }
            if (_facingLeft != flipLeft)
            {
                _flipScale.ScaleX = flipLeft ? -1.0 : 1.0;
                _facingLeft = flipLeft;
            }
        }

        private void RepositionAuxWindows()
        {
            string stateKey = GetCurrentStateKey();
            _engine.CurrentPetState = stateKey;
            var wa = PetUiHelpers.GetWorkAreaForPointDip(this, Left + Width / 2, Top + Height / 2);

            // 1) Position Persistent Status Bubble (per-state relative offset if configured, otherwise smart default!)
            Rect statusRect = Rect.Empty;
            if (_statusBubble != null && _statusBubble.IsVisible)
            {
                _statusBubble.UpdateLayout();
                double bw = _statusBubble.ActualWidth > 10 ? _statusBubble.ActualWidth : 220;
                double bh = _statusBubble.ActualHeight > 10 ? _statusBubble.ActualHeight : 140;

                RelativeOffset customBubbleOff = null;
                if (_cfg.petBubbleOffsets != null) _cfg.petBubbleOffsets.TryGetValue(stateKey, out customBubbleOff);

                if (_statusBubble.IsDraggingBox)
                {
                    statusRect = new Rect(_statusBubble.Left, _statusBubble.Top, bw, bh);
                }
                else if (customBubbleOff != null)
                {
                    double targetX = Left + customBubbleOff.dx;
                    double targetY = Top + customBubbleOff.dy;
                    var bWa = PetUiHelpers.GetWorkAreaForPointDip(_statusBubble, targetX + bw / 2, targetY + bh / 2);
                    double bx = Math.Max(bWa.Left + 2, Math.Min(bWa.Right - bw - 2, targetX));
                    double by = Math.Max(bWa.Top + 2, Math.Min(bWa.Bottom - bh - 2, targetY));
                    _statusBubble.Left = bx;
                    _statusBubble.Top = by;
                    statusRect = new Rect(bx, by, bw, bh);
                }
                else
                {
                    double bx, by;
                    if (_edgeState == PetEdgeState.Left)
                    {
                        bx = Left + Width - 10;
                        by = Top + (Height - bh) / 2;
                    }
                    else if (_edgeState == PetEdgeState.Right)
                    {
                        bx = Left - bw + 10;
                        by = Top + (Height - bh) / 2;
                    }
                    else if (_edgeState == PetEdgeState.Top)
                    {
                        bx = Left + (Width - bw) / 2;
                        by = Top + Height - 4;
                    }
                    else
                    {
                        // Prefer directly above the cat; nestle closer only when actually lying flat
                        bool isFlatPose = !_isHissingAlert && _tempPose == null && (_edgeState == PetEdgeState.Bottom || _isSleeping);
                        double visualTop = isFlatPose ? (Top + Height * 0.24) : Top;
                        if (visualTop - bh >= wa.Top + 6)
                        {
                            bx = Left + (Width - bw) / 2;
                            by = visualTop - bh + (isFlatPose ? 18 : 8);
                        }
                        else
                        {
                            bool spaceLeft = (Left - wa.Left) > (wa.Right - (Left + Width));
                            bx = spaceLeft ? (Left - bw + 8) : (Left + Width - 8);
                            by = Top + 8;
                        }
                    }

                    bx = Math.Max(wa.Left + 4, Math.Min(wa.Right - bw - 4, bx));
                    by = Math.Max(wa.Top + 4, Math.Min(wa.Bottom - bh - 4, by));
                    _statusBubble.Left = bx;
                    _statusBubble.Top = by;
                    statusRect = new Rect(bx, by, bw, bh);
                }
            }

            // 2) Position Cat Speech / Hissing Alert Dialog Box (per-state relative offset if configured, otherwise smart default!)
            if (_dialogWindow != null && _dialogWindow.IsVisible && !_dialogWindow.IsDraggingBox)
            {
                _dialogWindow.UpdateLayout();
                double dw = _dialogWindow.ActualWidth > 10 ? _dialogWindow.ActualWidth : 280;
                double dh = _dialogWindow.ActualHeight > 10 ? _dialogWindow.ActualHeight : 110;

                RelativeOffset customDlgOff = null;
                if (_cfg.petDialogOffsets != null) _cfg.petDialogOffsets.TryGetValue(stateKey, out customDlgOff);

                if (customDlgOff != null)
                {
                    double targetX = Left + customDlgOff.dx;
                    double targetY = Top + customDlgOff.dy;
                    var dWa = PetUiHelpers.GetWorkAreaForPointDip(_dialogWindow, targetX + dw / 2, targetY + dh / 2);
                    _dialogWindow.Left = Math.Max(dWa.Left + 2, Math.Min(dWa.Right - dw - 2, targetX));
                    _dialogWindow.Top = Math.Max(dWa.Top + 2, Math.Min(dWa.Bottom - dh - 2, targetY));
                    return;
                }

                double dx, dy;
                bool moreSpaceLeft = (Left - wa.Left) >= (wa.Right - (Left + Width));

                if (_edgeState == PetEdgeState.Left)
                {
                    dx = Left + Width - 6;
                    if (statusRect != Rect.Empty)
                    {
                        dy = (statusRect.Top - dh >= wa.Top + 4) ? (statusRect.Top - dh + 6) : (statusRect.Bottom - 6);
                    }
                    else
                    {
                        dy = Top + 4;
                    }
                }
                else if (_edgeState == PetEdgeState.Right)
                {
                    dx = Left - dw + 6;
                    if (statusRect != Rect.Empty)
                    {
                        dy = (statusRect.Top - dh >= wa.Top + 4) ? (statusRect.Top - dh + 6) : (statusRect.Bottom - 6);
                    }
                    else
                    {
                        dy = Top + 4;
                    }
                }
                else if (statusRect != Rect.Empty && Math.Abs(statusRect.Left + statusRect.Width / 2 - (Left + Width / 2)) < Width)
                {
                    // Status bubble is stacked vertically above/below -> put dialog beside the cat (or above status bubble)
                    dx = moreSpaceLeft ? (Left - dw + 6) : (Left + Width - 6);
                    dy = Top + Math.Max(0, (Height - dh) / 2);
                    if (dx < wa.Left + 4 || dx + dw > wa.Right - 4)
                    {
                        dx = Left + (Width - dw) / 2;
                        dy = statusRect.Top - dh - 2;
                    }
                }
                else
                {
                    dx = Left + (Width - dw) / 2;
                    dy = Top - dh + 16;
                    if (dy < wa.Top + 6)
                    {
                        dx = moreSpaceLeft ? (Left - dw + 6) : (Left + Width - 6);
                        dy = Top + 10;
                    }
                }

                dx = Math.Max(wa.Left + 4, Math.Min(wa.Right - dw - 4, dx));
                dy = Math.Max(wa.Top + 4, Math.Min(wa.Bottom - dh - 4, dy));
                _dialogWindow.Left = dx;
                _dialogWindow.Top = dy;
            }
        }
    }

    /// <summary>
    /// Dedicated STA WPF thread host cleanly callable from PowerShell (server.ps1).
    /// </summary>
    public class DesktopPetHost : IDisposable
    {
        private readonly MonitorEngine _engine;
        private readonly string _spriteDir;
        private readonly string _dashboardUrl;
        private readonly Action _onRequestExit;

        private Thread _uiThread;
        private Dispatcher _dispatcher;
        private GeminiPetWindow _petWindow;
        private readonly ManualResetEventSlim _readyEvent = new ManualResetEventSlim(false);
        private volatile bool _disposed = false;

        public bool IsReady { get; private set; }
        public string InitError { get; private set; }

        public DesktopPetHost(MonitorEngine engine, string spriteDir, string dashboardUrl, Action onRequestExit)
        {
            _engine = engine;
            _spriteDir = spriteDir;
            _dashboardUrl = dashboardUrl;
            _onRequestExit = onRequestExit;
        }

        public void Start()
        {
            _uiThread = new Thread(RunStaLoop)
            {
                IsBackground = true,
                Name = "GeminiPetWpfThread"
            };
            _uiThread.SetApartmentState(ApartmentState.STA);
            _uiThread.Start();
            _readyEvent.Wait(6000);
        }

        private void RunStaLoop()
        {
            try
            {
                // Avoid D3D9 render-thread freezes/crashes on laptop sleep-resume & hybrid GPU / virtual display switches
                try { RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly; } catch { }

                _dispatcher = Dispatcher.CurrentDispatcher;
                _dispatcher.UnhandledException += delegate(object s, DispatcherUnhandledExceptionEventArgs e)
                {
                    e.Handled = true;
                };

                _petWindow = new GeminiPetWindow(_engine, _spriteDir, _dashboardUrl, _onRequestExit);
                _engine.WakePetHandler = WakeAndVerify;
                _petWindow.Show();
                IsReady = true;
                _readyEvent.Set();
                Dispatcher.Run();
            }
            catch (Exception ex)
            {
                InitError = ex.ToString();
                _readyEvent.Set();
            }
            finally
            {
                IsReady = false;
                try { if (_engine.WakePetHandler == WakeAndVerify) _engine.WakePetHandler = null; } catch { }
            }
        }

        public bool IsHealthy()
        {
            if (_disposed || !IsReady || _uiThread == null || !_uiThread.IsAlive || _dispatcher == null || _dispatcher.HasShutdownStarted)
                return false;
            return PingDispatcher(1500);
        }

        public bool PingDispatcher(int timeoutMs)
        {
            if (_disposed || _dispatcher == null || _dispatcher.HasShutdownStarted || _uiThread == null || !_uiThread.IsAlive)
                return false;
            using (var ack = new ManualResetEventSlim(false))
            {
                try
                {
                    _dispatcher.BeginInvoke(new Action(delegate { try { ack.Set(); } catch { } }));
                    return ack.Wait(timeoutMs);
                }
                catch
                {
                    return false;
                }
            }
        }

        public bool WakeAndVerify()
        {
            if (_disposed || _dispatcher == null || _dispatcher.HasShutdownStarted || _uiThread == null || !_uiThread.IsAlive)
                return false;

            using (var ack = new ManualResetEventSlim(false))
            {
                bool ok = false;
                try
                {
                    _dispatcher.BeginInvoke(new Action(delegate
                    {
                        try
                        {
                            if (_petWindow == null)
                            {
                                _petWindow = new GeminiPetWindow(_engine, _spriteDir, _dashboardUrl, _onRequestExit);
                            }
                            _petWindow.WakeAndBringFront();
                            ok = _petWindow.IsVisible;
                        }
                        catch
                        {
                            ok = false;
                        }
                        finally
                        {
                            try { ack.Set(); } catch { }
                        }
                    }));
                    return ack.Wait(2200) && ok;
                }
                catch
                {
                    return false;
                }
            }
        }

        public void ShowCatAlert(AlertEvent alert)
        {
            if (_disposed || _petWindow == null) return;
            _petWindow.ShowCatAlert(alert);
        }

        public void ToggleVisible()
        {
            if (_disposed || _petWindow == null || _dispatcher == null) return;
            _dispatcher.BeginInvoke(new Action(delegate
            {
                bool next = !_petWindow.IsVisible;
                _petWindow.SetPetVisible(next);
            }));
        }

        public void OpenSettings()
        {
            if (_disposed || _petWindow == null) return;
            _petWindow.OpenSettingsDialog();
        }

        public void ToggleBubble()
        {
            if (_disposed || _petWindow == null) return;
            var cfg = _engine.GetConfigSnapshot();
            _petWindow.TogglePersistentBubble(!cfg.petBubbleEnabled);
        }

        public void ToggleMinimalMode()
        {
            if (_disposed || _petWindow == null) return;
            _petWindow.ToggleMinimalBubbleMode();
        }

        public void ToggleTheme()
        {
            if (_disposed || _petWindow == null) return;
            _petWindow.ToggleLightDarkTheme();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { if (_engine.WakePetHandler == WakeAndVerify) _engine.WakePetHandler = null; } catch { }
            try
            {
                if (_dispatcher != null && !_dispatcher.HasShutdownStarted)
                {
                    var op = _dispatcher.BeginInvoke(new Action(delegate
                    {
                        try
                        {
                            if (_petWindow != null)
                            {
                                _petWindow.AllowShutdownClose();
                                _petWindow.Close();
                            }
                        }
                        catch { }
                        try { _dispatcher.InvokeShutdown(); } catch { }
                    }));
                    op.Wait(TimeSpan.FromMilliseconds(1500));
                }
            }
            catch { }
            try { _readyEvent.Dispose(); } catch { }
        }
    }
}
