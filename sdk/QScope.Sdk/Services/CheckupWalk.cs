// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;

namespace QScope.Sdk;

/// <summary>
/// 体检用的共享遍历工具：树遍历与源码文件枚举。
/// 放 SDK 是因为四个功能包的体检（ICheckupProvider 实现）都要用同一套遍历，
/// 放在任何单个包里都会让其他包引用不到。
/// </summary>
public static class CheckupWalk
{
    /// <summary>深度优先遍历整棵界面树（含根）。</summary>
    public static IEnumerable<UiNode> Walk(IReadOnlyList<UiNode> roots)
    {
        var stack = new Stack<UiNode>(roots);
        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            yield return cur;
            foreach (var k in cur.Kids) stack.Push(k);
        }
    }

    /// <summary>
    /// 枚举工程里匹配模式的源码文件，跳过生成物目录（node_modules / obj / build 这类
    /// 「不该修改」名单里的，统计行数时也不该算进去）。无权限的目录静默跳过。
    /// </summary>
    public static IEnumerable<string> EnumerateSources(string root, string pattern, params string[] extraSkip)
    {
        var skip = new HashSet<string>(extraSkip, StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var dir = queue.Dequeue();
            var found = new List<string>();
            try
            {
                foreach (var sub in Directory.EnumerateDirectories(dir))
                    if (!skip.Contains(Path.GetFileName(sub)))
                        queue.Enqueue(sub);
                found.AddRange(Directory.EnumerateFiles(dir, pattern));
            }
            catch { /* 无权限的目录跳过，不因一个目录卡住体检 */ }
            foreach (var f in found) yield return f;
        }
    }
}
