// 量属性面板：每个分组占多高、总高多少、一屏能放下多少
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

internal static class Measure
{
    public static void Panel(Panel panel, string name, double visibleHeight = 850)
    {
        panel.Measure(new Size(620, double.PositiveInfinity));
        panel.Arrange(new Rect(0, 0, 620, Math.Max(1, panel.DesiredSize.Height)));
        panel.UpdateLayout();

        var rows = new List<(string header, double h)>();
        foreach (var child in panel.Children.OfType<GroupBox>())
        {
            child.Measure(new Size(620, double.PositiveInfinity));
            rows.Add((Ctx.HeaderText(child), Math.Round(child.ActualHeight > 0 ? child.ActualHeight : child.DesiredSize.Height)));
        }
        double total = rows.Sum(r => r.h);
        Console.WriteLine($"MEASURE|{name}|总高 {total:F0}px|可视 {visibleHeight:F0}px|超出 {Math.Max(0, total - visibleHeight):F0}px");
        foreach (var r in rows.OrderByDescending(r => r.h))
            Console.WriteLine($"   {r.h,5:F0}px  {r.header}");
    }
}
