// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Reflection;
using QScope.Sdk;

namespace QScope.Host.Services;

/// <summary>描述符的来路：内置（编译期引用）或磁盘（`plugins/<id>/`，反射创建）。</summary>
public enum ArchitectureSource
{
    Builtin,
    Disk,
}

/// <summary>注册表里的一条：描述符 + 来路（磁盘包带上目录，便于排错）。</summary>
public sealed record ArchitectureDescriptorEntry(
    IArchitectureDescriptor Descriptor, ArchitectureSource Source, string? Directory = null);

/// <summary>一次加载的结果：成功的条目 + 被拒的包（含原因）。</summary>
public sealed record ArchitectureLoadResult(
    IReadOnlyList<ArchitectureDescriptorEntry> Entries,
    IReadOnlyList<ArchitecturePackage> Rejected);

/// <summary>
/// 功能包注册表 —— 主壳认工程类型、设置页列架构、将来会话创建，都从这里取。
///
/// 来源两层：
///   1. **内置**：编译期引用的两个包（P3 完全动态化后可去掉）；
///   2. **磁盘**：扫描 `plugins/<id>/arch.json`，按清单里的 assembly 反射创建描述符。
///
/// 同 id 以内置为准：内置包在输出根目录还有一份拷贝，再从插件目录加载会得到
/// 第二个同名程序集实例——类型身份不同，`is` 判断会静默失败。
/// 单个包加载失败只进 <see cref="Rejected"/>，不影响其它包与主壳启动。
/// </summary>
public static class ArchitectureRegistry
{
    private static ArchitectureLoadResult? _default;

    /// <summary>实际使用的加载结果（首次访问时扫描一次，之后缓存）。</summary>
    public static ArchitectureLoadResult Default
        => _default ??= Load(ArchitecturePackageScanner.DefaultPluginsRoot, BuiltinDescriptors(), ShellVersion);

    /// <summary>主壳版本（取自程序集版本，与标题栏一致），用于校验清单里的 minShellVersion。</summary>
    public static Version ShellVersion
    {
        get
        {
            var v = typeof(ArchitectureRegistry).Assembly.GetName().Version;
            return v == null ? new Version(0, 0, 0) : new Version(v.Major, v.Minor, Math.Max(v.Build, 0));
        }
    }

    /// <summary>丢掉缓存，下次访问重新扫描（安装/卸载功能用；也方便测试）。</summary>
    public static void Reload() => _default = null;

    /// <summary>已注册的架构包。顺序即设置页的展示顺序。</summary>
    public static IReadOnlyList<IArchitectureDescriptor> Descriptors
        => Default.Entries.Select(e => e.Descriptor).ToList();

    /// <summary>注册表条目（含来路）。</summary>
    public static IReadOnlyList<ArchitectureDescriptorEntry> Entries => Default.Entries;

    /// <summary>扫描到但不能用的包（清单不合法、加载失败、id 冲突）。</summary>
    public static IReadOnlyList<ArchitecturePackage> Rejected => Default.Rejected;

    /// <summary>编译期内置的包：现在为空（三个包都从 plugins/ 加载）。保留入口供测试与回退。</summary>
    public static IReadOnlyList<IArchitectureDescriptor> BuiltinDescriptors()
        => Array.Empty<IArchitectureDescriptor>();

    /// <summary>
    /// 纯函数版加载：内置 + 扫描磁盘。测试直接调它，不污染全局缓存。
    /// </summary>
    public static ArchitectureLoadResult Load(
        string pluginsRoot,
        IEnumerable<IArchitectureDescriptor>? builtin = null,
        Version? shellVersion = null)
    {
        // 上次卸载留下的 .trash-* / .disabled 目录：启动时没有程序集占用，先清掉再扫描
        ArchitectureInstaller.PurgePending(pluginsRoot);

        var entries = new List<ArchitectureDescriptorEntry>();
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var d in builtin ?? Enumerable.Empty<IArchitectureDescriptor>())
        {
            if (!ids.Add(d.Manifest.Id)) continue;
            entries.Add(new ArchitectureDescriptorEntry(d, ArchitectureSource.Builtin));
        }

        var rejected = new List<ArchitecturePackage>();
        foreach (var package in ArchitecturePackageScanner.Scan(
                     pluginsRoot, ArchitectureApi.Version, shellVersion ?? ShellVersion))
        {
            if (!package.Ok || package.Manifest == null)
            {
                rejected.Add(package);
                continue;
            }
            if (ids.Contains(package.Manifest.Id)) continue;   // 内置已有，跳过

            try
            {
                var descriptor = Create(package.Directory, package.Manifest);
                if (!string.Equals(descriptor.Manifest.Id, package.Manifest.Id,
                        StringComparison.OrdinalIgnoreCase))
                {
                    rejected.Add(new ArchitecturePackage(package.Directory, package.Manifest,
                        $"实现自报 id 与清单不一致：{descriptor.Manifest.Id}"));
                    continue;
                }
                ids.Add(descriptor.Manifest.Id);
                entries.Add(new ArchitectureDescriptorEntry(
                    descriptor, ArchitectureSource.Disk, package.Directory));
            }
            catch (Exception ex)
            {
                rejected.Add(new ArchitecturePackage(package.Directory, package.Manifest,
                    "加载失败：" + ex.Message));
            }
        }

        return new ArchitectureLoadResult(entries, rejected);
    }

    /// <summary>
    /// 创建探针会话：找实现了 <see cref="IProbeEngineProvider"/> 的包（目前是 PyQt）。
    /// 主壳只认能力接口，不引用任何包类型；包缺失/构造失败返回 null，由调用方降级。
    /// </summary>
    public static IProbeSession? CreateProbeSession()
    {
        foreach (var d in Descriptors)
        {
            if (d is not IProbeEngineProvider provider) continue;
            try { return provider.CreateProbeSession(); }
            catch { return null; }
        }
        return null;
    }

    /// <summary>按工程类型创建对应探针会话；kind 为空时退回第一个实现（兼容旧调用）。</summary>
    public static IProbeSession? CreateProbeSession(string? kind)
    {
        IProbeEngineProvider? first = null;
        foreach (var d in Descriptors)
        {
            if (d is not IProbeEngineProvider provider) continue;
            first ??= provider;
            if (string.IsNullOrWhiteSpace(kind)) continue;
            if (!string.Equals(d.Manifest.Kind, kind, StringComparison.OrdinalIgnoreCase)) continue;
            try { return provider.CreateProbeSession(); }
            catch { return null; }
        }
        if (!string.IsNullOrWhiteSpace(kind)) return null;   // 指定了类型但没包认领：绝不拿别的会话顶替
        if (first == null) return null;
        try { return first.CreateProbeSession(); }
        catch { return null; }
    }

    /// <summary>该 kind 的探针是否需要外部 Python（PyQt 是，WPF 等进程内探针不是）。</summary>
    public static bool RequiresPythonRuntime(string kind)
    {
        foreach (var d in Descriptors)
        {
            if (d is not IProbeEngineProvider provider) continue;
            if (!string.Equals(d.Manifest.Kind, kind, StringComparison.OrdinalIgnoreCase)) continue;
            return provider.RequiresPythonRuntime;
        }
        return true;   // 找不到实现时维持旧行为，交给 Offline 会话兜底
    }

    /// <summary>按 kind 取清单展示名（模式标签用）；找不到返回 null。</summary>
    public static string? DisplayNameFor(string kind)
    {
        foreach (var d in Descriptors)
        {
            if (string.Equals(d.Manifest.Kind, kind, StringComparison.OrdinalIgnoreCase))
                return d.Manifest.Name;
        }
        return null;
    }

    /// <summary>
    /// 把 MCP 工具调用分发给实现了 <see cref="IMcpCommandHandler"/> 的包。
    /// 没有包认领时返回 null，由调用方回"未知工具"。
    /// </summary>
    public static string? HandleMcpTool(string tool, string argsJson)
    {
        foreach (var d in Descriptors)
        {
            if (d is not IMcpCommandHandler handler) continue;
            try
            {
                if (handler.CanHandle(tool)) return handler.Handle(argsJson);
            }
            catch (Exception ex) { return "执行失败：" + ex.Message; }
        }
        return null;
    }

    /// <summary>创建安卓工作区：找实现了 <see cref="IAndroidEngineProvider"/> 的包。</summary>
    public static IAndroidWorkspace? CreateAndroidWorkspace(IHostServices host)
    {
        foreach (var d in Descriptors)
        {
            if (d is not IAndroidEngineProvider provider) continue;
            try { return provider.CreateAndroidWorkspace(host); }
            catch { return null; }
        }
        return null;
    }

    /// <summary>
    /// 创建网页引擎：找实现了 <see cref="IWebEngineProvider"/> 的包（目前是 HTML）。
    /// 浏览器控件由主壳创建后经 <see cref="EngineUi"/> 传入。
    /// </summary>
    public static IWebModeController? CreateWebController(IHostServices host, EngineUi ui)
    {
        foreach (var d in Descriptors)
        {
            if (d is not IWebEngineProvider provider) continue;
            try { return provider.CreateWebController(host, ui); }
            catch { return null; }
        }
        return null;
    }

    /// <summary>
    /// 某种架构不可用时，给用户看的原因。
    /// 已注册返回空串；否则优先返回扫描/加载时的具体错误（版本不符、缺程序集、加载失败），
    /// 都没有就说明没安装。
    /// </summary>
    public static string MissingReason(string kind)
    {
        if (FindByKind(kind) != null) return "";

        foreach (var p in Rejected)
        {
            if (p.Manifest != null && string.Equals(p.Manifest.Kind, kind, StringComparison.OrdinalIgnoreCase))
                return p.Error ?? "功能包加载失败";
        }
        return "未安装对应的功能包（plugins\\ 下没有可用的包）";
    }

    /// <summary>按主类型标识找功能包（工程卡片徽标、将来按 kind 找会话都走它）。</summary>
    public static IArchitectureDescriptor? FindByKind(string? kind)
    {
        if (string.IsNullOrEmpty(kind)) return null;
        foreach (var e in Entries)
            if (e.Descriptor.Manifest.Kind == kind) return e.Descriptor;
        return null;
    }

    /// <summary>工程卡片徽标文字；认不出的 kind 返回 null，由调用方决定兜底文案。</summary>
    /// <summary>未知架构的徽标兜底色（中性灰）。</summary>
    public const string DefaultBadgeColor = "#5F5E5A";

    /// <summary>
    /// 徽标底色：由功能包清单自己声明（arch.json 的 badgeColor），
    /// 主壳不再按 Kind 写死分支——新增架构不用回来改宿主。
    /// </summary>
    public static string BadgeColorFor(string? kind)
    {
        string color = FindByKind(kind)?.Manifest.BadgeColor ?? "";
        if (color.Length == 7 && color[0] == '#'
            && color.Skip(1).All(Uri.IsHexDigit))
            return color;
        return DefaultBadgeColor;
    }

    public static string? BadgeFor(string? kind)
    {
        var badge = FindByKind(kind)?.Manifest.Badge;
        return string.IsNullOrEmpty(badge) ? null : badge;
    }

    /// <summary>
    /// 工程分型：按 <see cref="IProjectProbe.Priority"/> 从大到小询问，第一个认领的生效。
    ///
    /// 兜底放在这里而不是各调用点：安卓还没拆成包，主壳先替它回答；
    /// 等安卓成包，删掉这一段、加一个描述符即可，两个调用点都不用动。
    /// </summary>
    public static ProjectMatch? Detect(string folder)
    {
        foreach (var d in Descriptors.OrderByDescending(x => x.Prober.Priority))
        {
            try
            {
                if (d.Prober.Detect(folder) is { } m) return m;
            }
            catch
            {
                // 单个包的探测出错不该让"添加工程"整体失败；继续问下一个。
            }
        }

        // 安卓：没有入口文件，靠 Gradle 结构认领。包在时由它的 prober 先认领，
        // 这里只是包缺失时仍能识别（卡片照常进库，打开时提示缺包）。
        if (EntryProbe.IsAndroidProject(folder))
            return new ProjectMatch("android", null, "Android");

        return null;
    }

    /// <summary>从包目录反射创建描述符：找第一个有无参构造的 IArchitectureDescriptor 实现。</summary>
    private static IArchitectureDescriptor Create(string dir, ArchitectureManifest manifest)
    {
        var assembly = Assembly.LoadFrom(Path.Combine(dir, manifest.Assembly));

        Type[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            // 依赖缺失时只抛这个：能拿到的类型继续找，找不到再报错
            types = ex.Types.Where(t => t != null).Cast<Type>().ToArray();
        }

        var type = types.FirstOrDefault(t =>
            t is { IsAbstract: false, IsInterface: false }
            && typeof(IArchitectureDescriptor).IsAssignableFrom(t)
            && t.GetConstructor(Type.EmptyTypes) != null);

        if (type == null)
            throw new InvalidOperationException(
                "入口程序集里没有 IArchitectureDescriptor 实现（需要无参构造）");

        return (IArchitectureDescriptor)Activator.CreateInstance(type)!;
    }
}
