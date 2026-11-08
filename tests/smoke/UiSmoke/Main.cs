internal static class Entry
{
    [System.STAThread]
    static void Main()
    {
        Ctx.Init();
        try { ScenesQt.Run(); } catch (System.Exception ex) { System.Console.WriteLine("SCENE-QT-ERROR|" + ex); }
        try { ScenesWeb.Run(); } catch (System.Exception ex) { System.Console.WriteLine("SCENE-WEB-ERROR|" + ex); }
        try { ScenesColorPicker.Run(); } catch (System.Exception ex) { System.Console.WriteLine("SCENE-COLOR-ERROR|" + ex); }
        System.Console.WriteLine("RESULT|" + Ctx.Dump());

        // 双击 exe（交互式控制台）时停一下：否则窗口一闪而过，用户以为"打不开"——
        // 其实已经跑完了，只是没机会看结果。被管道/重定向调用时（命令行、脚本）
        // 不停，避免自动化被卡住。
        if (!System.Console.IsInputRedirected)
        {
            System.Console.WriteLine();
            System.Console.WriteLine("截图可以用这行命令直接打开（复制到 Win+R 或 cmd 回车）：");
            System.Console.WriteLine($"  explorer \"{Ctx.OutDir}\"");
            System.Console.WriteLine("按任意键退出…");
            try { System.Console.ReadKey(true); } catch { /* 没有控制台时忽略 */ }
        }
    }
}
