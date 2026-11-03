// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QScope.Host.Models;
using QScope.Host.Services;

namespace QScope.Host;

// MainWindow 的 partial 拆分：安卓工作区的**呈现**部分。
//
// 为什么不放在 AndroidConnectDialog 里：安卓和 PyQt / 网页共用主窗口的控件树、
// 属性面板和预览区（用户明确要求"不要单独走一条"）。连接窗口只负责连设备，
// 一旦连上，看树、看属性、点截图反查全在这里——和另外两个模式是同一套操作。
public partial class MainWindow : Window
{
    /// <summary>最近一次真机截图（点截图反查控件要按它的像素尺寸换算坐标）。</summary>
    private BitmapSource? _androidShot;
    /// <summary>真机触摸监听：手机上点哪儿，树就跳到哪个控件。</summary>
    private readonly Services.AndroidTouchPick _touchPick = new();
    private bool _touchPickWired;

    /// <summary>把连接状态同步到底部指示器与按钮可用性（连上后"未连接"一直不改是之前的 bug）。</summary>
    private void UpdateAndroidState()
    {
        if (_mode != "android") return;
        bool on = _android.IsConnected;
        DotState.Fill = on ? OkBrush : (Brush)FindResource("TextDimBrush");
        TxtState.Text = on ? $"已连接 {_android.Serial}" : "未连接设备";
        SyncModeButtons();
    }

    /// <summary>
    /// 开始真机点击拾取。没有截图就拿不到屏幕尺寸，先补一张再自动打开开关。
    /// </summary>
    private void StartAndroidTouchPick()
    {
        if (!_android.IsConnected)
        {
            AppendLog("先连接设备：工具 → 连接 Android 设备。");
            BtnPick.IsChecked = false;
            return;
        }
        if (_androidShot == null)
        {
            AppendLog("正在截图以获取屏幕尺寸…");
            BtnPick.IsChecked = false;
            _ = Task.Run(() =>
            {
                byte[]? png = _android.Screenshot();
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (png == null) { AppendLog("截图失败，无法开始拾取。"); return; }
                    SetAndroidShot(png);
                    BtnPick.IsChecked = true;   // 有了尺寸，再走一次就真启动了
                }));
            });
            return;
        }

        if (!_touchPickWired)
        {
            _touchPick.Tapped += (x, y) => Dispatcher.BeginInvoke(new Action(() => OnAndroidTapped(x, y)));
            _touchPick.Stopped += message => Dispatcher.BeginInvoke(new Action(() =>
            {
                AppendLog(message);
                if (BtnPick.IsChecked == true) BtnPick.IsChecked = false;
            }));
            _touchPickWired = true;
        }

        var (ok, msg) = _touchPick.Start(_android.Adb!, _android.Serial!,
            _androidShot.PixelWidth, _androidShot.PixelHeight);
        AppendLog(ok ? msg : "拾取启动失败：" + msg);
        if (!ok) { BtnPick.IsChecked = false; return; }
        AppendLog("拾取已开：直接在手机上点任意控件，树会自动跳过去（点完会自动重抓）。");
    }

    private void StopAndroidTouchPick() => _touchPick.Stop();

    /// <summary>
    /// 手机上点了一下：先重抓（点击可能已经让界面变了），再按坐标命中控件并选中。
    /// dump 在后台线程跑——同步做会把 UI 冻住半秒以上。
    /// </summary>
    private async void OnAndroidTapped(int x, int y)
    {
        if (_mode != "android" || !_android.IsConnected) return;
        var (ok, message, count, tops) = await Task.Run(() =>
        {
            var result = _android.Load();
            return (result.Ok, result.Message, _android.NodeCount, _android.RootList.Count);
        });
        if (!ok) { AppendLog(message); return; }

        _rootList.Clear();
        foreach (var root in _android.RootList) _rootList.Add(root);
        ApplyFilter();
        TxtStats.Text = $"{tops} 个顶层 / {count} 个节点";

        var hit = _android.HitTest(x, y);
        if (hit == null) { AppendLog($"手机点 ({x}, {y}) 没命中任何控件。"); return; }
        var ui = FindById(_rootList, hit.Id);
        if (ui != null) SelectNodeInView(ui);
        AppendLog($"手机点 ({x}, {y}) → {hit.Cls} {hit.ObjectName}");
        RefreshAndroidScreenshot();
    }

    /// <summary>
    /// 打开一个 Android 工程：先进安卓模式（主树 + 属性面板），再弹连接窗口连设备。
    /// 连接窗口关掉后，若设备已连上就自动建索引 + 抓树——用户不用再点第二遍。
    /// </summary>
    private void OpenAndroidWorkspace(ProjectRecord rec)
    {
        var generation = InvalidateProjectOperations();
        _current = rec;
        _inLibrary = false;
        _thumbPending = false;
        ClearPyQtUndo();

        _settings.AndroidProject = rec.Path;
        _settings.Save();
        _android.SetProject(rec.Path);
        _android.Detach();          // 换工程不沿用上一台设备的状态
        _rootList.Clear();
        _selected = null;

        LibraryRoot.Visibility = Visibility.Collapsed;
        TxtProjectName.Text = rec.DisplayName;
        SetMode("android", force: true);
        RefreshGitStatus(rec, generation);

        Views.AndroidConnectDialog.Show(this, _android);

        // 连接窗口负责把设备和工程交接过来，但底部的连接状态是主窗口的，
        // 必须在这里刷一次——否则连上了还一直显示「未连接」（用户报过这个）。
        UpdateAndroidState();

        if (!_android.IsConnected)
        {
            AppendLog("没有连接设备。工具栏「刷新」暂不可用；工具 → 连接 Android 设备 可随时重连。");
            return;
        }

        if (_android.BuildIndex(out string indexMessage)) AppendLog(indexMessage);
        else AppendLog("布局索引未建立：" + indexMessage);
        ReloadAndroidTree(null);
    }

    /// <summary>
    /// 抓一次真机界面树并渲染到主树。
    /// keepId 是刷新前选中节点的 id 路径（"0/1/2"）：点一下「点击」就丢选中，
    /// 用户得重新在几百个节点里找回来，所以位置没变就还选它。
    /// </summary>
    private void ReloadAndroidTree(string? keepId)
    {
        if (_mode != "android") return;
        if (!_android.IsConnected)
        {
            AppendLog("还没有连接设备：工具 → 连接 Android 设备。");
            return;
        }
        SetBusy(true);
        _ = Task.Run(() =>
        {
            var (ok, message) = _android.Load();
            Dispatcher.BeginInvoke(new Action(() =>
            {
                AppendLog(message);
                if (ok)
                {
                    _rootList.Clear();
                    foreach (var root in _android.RootList) _rootList.Add(root);
                    ApplyFilter();
                    TxtStats.Text = $"{_android.RootList.Count} 个顶层 / {_android.NodeCount} 个节点";
                    if (!string.IsNullOrEmpty(keepId))
                    {
                        var keep = FindById(_rootList, keepId!);
                        if (keep != null) SelectNodeInView(keep);
                    }
                    RefreshAndroidScreenshot();
                }
                SetBusy(false);
                SyncModeButtons();
            }));
        });
    }

    /// <summary>抓一张真机整屏截图放进预览区（安卓模式下预览区显示的就是设备画面）。</summary>
    private void RefreshAndroidScreenshot()
    {
        if (_mode != "android" || !_android.IsConnected) return;
        _ = Task.Run(() =>
        {
            byte[]? png = _android.Screenshot();
            if (png == null)
            {
                Dispatcher.BeginInvoke(new Action(() => AppendLog("截图失败（设备可能掉线或锁屏）。")));
                return;
            }
            Dispatcher.BeginInvoke(new Action(() => SetAndroidShot(png)));
        });
    }

    /// <summary>截图字节 → 右侧整列的真机画面（顺便记住像素尺寸，拾取与反查都按它换算）。</summary>
    private void SetAndroidShot(byte[] png)
    {
        try
        {
            var bmp = new BitmapImage();
            using (var ms = new MemoryStream(png))
            {
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;   // 立刻读进内存，流关掉也不影响
                bmp.StreamSource = ms;
                bmp.EndInit();
            }
            bmp.Freeze();
            _androidShot = bmp;
            AndroidScreenImage.Source = bmp;
            AndroidScreenBorder.Visibility = Visibility.Visible;
            AndroidScreenHint.Text = $"{bmp.PixelWidth}×{bmp.PixelHeight} · 点画面任意位置反查控件";
            ShowAndroidMark(_selected);
        }
        catch (Exception ex)
        {
            AppendLog("截图解码失败：" + ex.Message);
        }
    }

    /// <summary>
    /// 在真机画面上画选中框。截图按 Uniform 缩放后居中留边，位置必须按"实际绘制区域"换算，
    /// 直接用宿主宽高会把框画偏。
    /// </summary>
    private void ShowAndroidMark(UiNode? node)
    {
        if (_mode != "android" || node == null || _androidShot == null
            || AndroidScreenHost.ActualWidth <= 1 || AndroidScreenHost.ActualHeight <= 1)
        {
            AndroidScreenMark.Visibility = Visibility.Collapsed;
            return;
        }
        double scale = Math.Min(AndroidScreenHost.ActualWidth / _androidShot.PixelWidth,
                                AndroidScreenHost.ActualHeight / _androidShot.PixelHeight);
        double offsetX = (AndroidScreenHost.ActualWidth - _androidShot.PixelWidth * scale) / 2;
        double offsetY = (AndroidScreenHost.ActualHeight - _androidShot.PixelHeight * scale) / 2;

        Canvas.SetLeft(AndroidScreenMark, offsetX + node.X * scale);
        Canvas.SetTop(AndroidScreenMark, offsetY + node.Y * scale);
        AndroidScreenMark.Width = Math.Max(2, node.W * scale);
        AndroidScreenMark.Height = Math.Max(2, node.H * scale);
        AndroidScreenMark.Visibility = Visibility.Visible;
    }

    private void AndroidScreenHost_SizeChanged(object sender, SizeChangedEventArgs e) => ShowAndroidMark(_selected);

    private void PreviewHost_SizeChanged(object sender, SizeChangedEventArgs e) => ShowAndroidMark(_selected);

    /// <summary>
    /// 点真机画面反查控件：屏幕坐标 → 设备像素 → 命中测试 → 在树里选中。
    /// 比在几百个节点里按层级找快得多，这也是安卓模式下最主要的选择方式。
    /// </summary>
    private void AndroidScreen_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        => HandleAndroidScreenClick(AndroidScreenHost, e);

    private void PreviewArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        => HandleAndroidScreenClick(PreviewHost, e);

    private void HandleAndroidScreenClick(FrameworkElement host, MouseButtonEventArgs e)
    {
        if (_mode != "android" || _androidShot == null) return;
        if (host.ActualWidth <= 1 || host.ActualHeight <= 1) return;

        double scale = Math.Min(host.ActualWidth / _androidShot.PixelWidth,
                                host.ActualHeight / _androidShot.PixelHeight);
        if (scale <= 0) return;
        double offsetX = (host.ActualWidth - _androidShot.PixelWidth * scale) / 2;
        double offsetY = (host.ActualHeight - _androidShot.PixelHeight * scale) / 2;

        var pt = e.GetPosition(host);
        int dx = (int)((pt.X - offsetX) / scale);
        int dy = (int)((pt.Y - offsetY) / scale);
        if (dx < 0 || dy < 0 || dx >= _androidShot.PixelWidth || dy >= _androidShot.PixelHeight) return;

        var hit = _android.HitTest(dx, dy);
        if (hit == null)
        {
            AppendLog($"点 ({dx}, {dy}) 没命中任何控件。");
            return;
        }
        var ui = FindById(_rootList, hit.Id);
        if (ui != null) SelectNodeInView(ui);
        AppendLog($"点 ({dx}, {dy}) → {hit.Cls} {hit.ObjectName}");
    }
}
