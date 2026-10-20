// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
namespace QScope.Host.Services;

/// <summary>
/// 控件树的展开状态记忆。
///
/// 为什么不只用控件的运行时 id：那个 id 是 <c>id(widget)</c> 的十六进制，控件被销毁
/// 重建后就会变，Qt 甚至会把同一块地址复用给新控件。只按 id 记，用户刚展开的节点
/// 在下一次快照里就成了"陌生节点"，被当成新节点插入、默认收起 —— 表现出来就是
/// **"展开一下子又关上"**，而且因为节点在不停重建，点都点不中。
///
/// 所以按**稳定身份**记：objectName + 类名 + 从窗口往下的父链。
/// 这三样在控件重建后通常不变，正好用来认出"还是那个位置的那个控件"。
///
/// 同时修掉一个反向毛病：以前只往里加、从不删，于是用户**收起**的节点
/// 下一次刷新又会自己弹开。现在 Capture 会同时记录收起。
/// 抽成独立类是为了能直接测（不再只能靠肉眼在界面上看）。
/// </summary>
public sealed class UiTreeExpansion
{
    private readonly HashSet<string> _byId = new(StringComparer.Ordinal);
    private readonly HashSet<string> _byKey = new(StringComparer.Ordinal);

    /// <summary>节点身份 + 它当前的展开状态。</summary>
    public readonly record struct NodeRef(string Id, string StableKey, bool IsExpanded);

    /// <summary>
    /// 由「自身名字/类名 + 父节点的 key」拼出稳定身份。
    /// 有 objectName 用它（最稳），否则退回类名；再带上父链避免同名兄弟串味。
    /// </summary>
    public static string ComposeKey(string? objectName, string? cls, string? parentKey)
    {
        var self = !string.IsNullOrEmpty(objectName)
            ? (objectName + ":" + cls)
            : (cls ?? "?");
        return string.IsNullOrEmpty(parentKey) ? self : parentKey + "/" + self;
    }

    /// <summary>
    /// 记下当前快照里每个节点的展开/收起状态。**展开和收起都要记** ——
    /// 只记展开的话，用户收起的节点下次刷新会自己弹开。
    /// </summary>
    public void Capture(IEnumerable<NodeRef> nodes)
    {
        foreach (var n in nodes)
        {
            if (string.IsNullOrEmpty(n.Id)) continue;
            if (n.IsExpanded)
            {
                _byId.Add(n.Id);
                if (!string.IsNullOrEmpty(n.StableKey)) _byKey.Add(n.StableKey);
            }
            else
            {
                _byId.Remove(n.Id);
                if (!string.IsNullOrEmpty(n.StableKey)) _byKey.Remove(n.StableKey);
            }
        }
    }

    /// <summary>
    /// 这个节点现在是否应该是展开的。
    /// 先按 id 认，认不出再按稳定身份认 —— 后者正是控件被重建后的兜底，
    /// 没有它就会出现"展开一下子又关上"。
    /// </summary>
    public bool ShouldExpand(string? id, string? stableKey)
    {
        if (!string.IsNullOrEmpty(id) && _byId.Contains(id)) return true;
        return !string.IsNullOrEmpty(stableKey) && _byKey.Contains(stableKey);
    }

    /// <summary>丢弃本快照里已不存在的节点（控件销毁后 id 可能被新控件复用，留着会串味）。</summary>
    public void Prune(IEnumerable<NodeRef> nodes)
    {
        var liveIds = new HashSet<string>(StringComparer.Ordinal);
        var liveKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var n in nodes)
        {
            if (!string.IsNullOrEmpty(n.Id)) liveIds.Add(n.Id);
            if (!string.IsNullOrEmpty(n.StableKey)) liveKeys.Add(n.StableKey);
        }
        _byId.IntersectWith(liveIds);
        _byKey.IntersectWith(liveKeys);
    }

    /// <summary>给工程记录用：记住的展开节点（id 与稳定身份都存，重建后还能认出来）。</summary>
    public IEnumerable<string> SnapshotIds => _byId;
    public IEnumerable<string> SnapshotKeys => _byKey;
    public int Count => _byId.Count;

    /// <summary>从工程记录恢复。</summary>
    public void Load(IEnumerable<string>? ids, IEnumerable<string>? keys)
    {
        _byId.Clear();
        _byKey.Clear();
        if (ids != null) foreach (var s in ids) if (!string.IsNullOrEmpty(s)) _byId.Add(s);
        if (keys != null) foreach (var s in keys) if (!string.IsNullOrEmpty(s)) _byKey.Add(s);
    }
}
