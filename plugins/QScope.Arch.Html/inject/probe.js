// Copyright (C) 2026 dudu <https://duadu.cc>
// SPDX-License-Identifier: GPL-3.0-or-later
/* QScope 网页探测脚本（注入到被测页面，随每次导航自动执行）。
 *
 * 设计约束：
 *  - 不污染页面语义：高亮 overlay 打上 data-qscope 标记并在枚举时排除；
 *    元素身份用 CSS 路径（body > tag:nth-of-type(n)）表示，不往 DOM 写属性。
 *  - 拉取式树 + 推送式事件：宿主用 ExecuteScriptAsync 调 __qscope.enum() 拉
 *    整树 JSON；拾取/日志等小事件用 postMessage 推送。
 *  - 所有入口挂 window.__qscope 命名空间，防重入。
 */
(() => {
  if (window.__qscope) return;
  // 只在顶层文档运行：iframe 里的文档由主文档的枚举/resolve 统一处理
  // （否则 iframe 内的探针会用自己的短路径上报，在主文档里错误命中同名元素）
  try {
    if (window.top !== window) return;
  } catch (_) { /* 跨源访问 top 被拒：说明在 iframe 里，同样不运行 */ }
  try {

  var IGNORE_TAGS = { SCRIPT: 1, STYLE: 1, META: 1, LINK: 1, TITLE: 1,
                      HEAD: 1, NOSCRIPT: 1, TEMPLATE: 1, BASE: 1 };
  var MAX_DEPTH = 14;
  var MAX_TEXT = 80;
  // 节点总数上限：超大页面只枚举前 MAX_NODES 个，truncated=true 提示宿主
  var MAX_NODES = 4000;
  var nodeCount = 0;

  // ---------------- 工具 ----------------

  function rgbToHex(color) {
    // "rgb(255, 0, 0)" / "rgba(...)" / "transparent" -> "#RRGGBB" / ""
    if (!color) return "";
    var m = color.match(/rgba?\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)/);
    if (!m) return "";
    var r = +m[1], g = +m[2], b = +m[3];
    if (r === 0 && g === 0 && b === 0 && /rgba\(\s*0\s*,\s*0\s*,\s*0\s*,\s*0/.test(color)) return "";
    var h = function (v) { return ("0" + v.toString(16)).slice(-2).toUpperCase(); };
    return "#" + h(r) + h(g) + h(b);
  }

  // CSS 路径：body > section:nth-of-type(2) > h1 —— 与宿主/回写共用同一寻径规则。
  // nth-of-type 只数同标签元素兄弟，与空白文本节点无关。
  // 段内公共逻辑：相对某个根（shadowRoot / iframe 的 documentElement / 主文档 body）的一段
  function pathSegs(el, stopAt) {
    var parts = [];
    var cur = el;
    while (cur && cur.nodeType === 1 && cur !== stopAt) {
      var seg = cur.tagName.toLowerCase();
      var parent = cur.parentElement;
      if (parent) {
        var sibs = [];
        for (var i = 0; i < parent.children.length; i++) {
          if (parent.children[i].tagName === cur.tagName) sibs.push(parent.children[i]);
        }
        if (sibs.length > 1) seg += ":nth-of-type(" + (sibs.indexOf(cur) + 1) + ")";
      }
      parts.unshift(seg);
      cur = parent;
    }
    return parts;
  }

  // 在 el.ownerDocument（主文档）里找承载该 iframe 文档的 <iframe> 元素。
  // 只查主文档：iframe 套 iframe 的二级嵌套不支持（路径会退化为主文档同段）。
  function findFrameHost(doc) {
    try {
      var frames = document.querySelectorAll("iframe");
      for (var i = 0; i < frames.length; i++) {
        if (frames[i].contentDocument === doc) return frames[i];
      }
    } catch (e) { /* 跨源 contentDocument 抛错：当不支持 */ }
    return null;
  }

  function cssPath(el) {
    if (el === document.documentElement) return "html";
    if (el === document.body) return "body";
    // 跨文档边界 1：open shadow root（closed 拿不到 root，天然不支持）。
    // 形如 host路径 >>> shadow内相对段（shadowRoot 里没有 body，段不带 body 前缀）
    var root = el.getRootNode ? el.getRootNode() : null;
    if (root && root !== document && root.nodeType === 11) {
      return cssPath(root.host) + " >>> " + pathSegs(el, root).join(" > ");
    }
    // 跨文档边界 2：同源 iframe 文档。段保留 body 前缀（querySelector 在那个文档里解析）
    if (el.ownerDocument && el.ownerDocument !== document) {
      var host = findFrameHost(el.ownerDocument);
      if (host) {
        return cssPath(host) + " >>> " + pathSegs(el, el.ownerDocument.documentElement).join(" > ");
      }
    }
    var parts = pathSegs(el, document.body);
    parts.unshift("body");
    return parts.join(" > ");
  }

  function identityPath(el) {
    var route = [];
    if (el === document.documentElement) return [{ t: el.tagName, id: el.getAttribute("id") || "", c: el.getAttribute("class") || "" }];
    var cur = el;
    while (cur && cur.nodeType === 1 && cur !== document.body) {
      route.push(cur);
      cur = cur.parentElement;
    }
    if (document.body) route.push(document.body);
    route.reverse();
    return route.map(function (node) {
      return { t: node.tagName, id: node.getAttribute("id") || "", c: node.getAttribute("class") || "" };
    });
  }

  function resolve(path) {
    if (path === "html") return document.documentElement;
    try {
      // 跨文档边界（cssPath 的 " >>> "）：第一段在主文档，之后每段
      // 降入前一元素的 shadowRoot（优先）或同源 iframe 的 contentDocument
      if (path.indexOf(" >>> ") < 0) return document.querySelector(path);
      var segs = path.split(" >>> ");
      var cur = document.querySelector(segs[0]);
      for (var i = 1; cur && i < segs.length; i++) {
        var sel = segs[i];
        var next = null;
        try {
          if (cur.shadowRoot) next = cur.shadowRoot.querySelector(sel);
          else if (cur.tagName === "IFRAME") {
            var d = cur.contentDocument;
            next = d ? d.querySelector(sel) : null;
          }
        } catch (_) { next = null; }
        cur = next;
      }
      return cur;
    } catch (e) {
      return null;
    }
  }

  function ownText(el) {
    // 只取**第一个**非空直接文本节点：属性面板里显示什么，setText 就改什么。
    // 之前把所有直接文本节点拼起来显示（"A B"），但 setText 只改第一个（得到 "C B"），
    // 用户看到的和实际改掉的不是同一段文字。
    for (var i = 0; i < el.childNodes.length; i++) {
      var n = el.childNodes[i];
      if (n.nodeType === 3) {
        var t = n.data.replace(/\s+/g, " ").trim();
        if (t) return t.slice(0, MAX_TEXT);
      }
    }
    return "";
  }

  // 文本是否被 MAX_TEXT 截断过。截断后的文本不能用来做撤销基准
  // （会把 80 字以后的内容一起丢掉），宿主据此放弃这条撤销。
  function ownTextTruncated(el) {
    for (var i = 0; i < el.childNodes.length; i++) {
      var n = el.childNodes[i];
      if (n.nodeType === 3) {
        var t = n.data.replace(/\s+/g, " ").trim();
        if (t) return t.length > MAX_TEXT;
      }
    }
    return false;
  }

  // 文字写在子元素里（`<button><span>保存</span></button>` 是最常见的写法）：
  // 直接文本节点是空的，树里就只剩一个没名字的 BUTTON。
  // 这里只做**只读**摘要 —— setText 改的是直接文本节点，所以这段字改不了，
  // 面板必须标明"来自子元素"，不能让用户以为改得动。
  // 只对交互/表单类标签兜底：容器（div/section）也取 textContent 的话，
  // 树会变成一整片重复的正文，反而更难找东西。
  var TEXT_FALLBACK_TAGS = { BUTTON: 1, A: 1, LABEL: 1, SUMMARY: 1, OPTION: 1,
                             LEGEND: 1, FIGCAPTION: 1 };

  function descendantText(el) {
    if (!TEXT_FALLBACK_TAGS[el.tagName]) return "";
    var t = (el.textContent || "").replace(/\s+/g, " ").trim();
    return t.slice(0, MAX_TEXT);
  }

  // 表单/媒体状态。这些既不在样式里、也不在属性白名单里，但排查
  // 「按钮为什么点不动 / 这张图是不是破的 / 输入框里现在是什么」全靠它们。
  // 与 PyQt 侧已有 enabled/value/checked 对齐 —— 两边不该一个有一个没有。
  function stateOf(el) {
    var out = {};
    var tag = el.tagName;
    if (el.disabled === true || el.getAttribute("aria-disabled") === "true") out.dis = true;
    if (el.readOnly === true) out.ro = true;

    if (tag === "INPUT") {
      var type = (el.getAttribute("type") || "text").toLowerCase();
      if (type === "checkbox" || type === "radio") out.chk = el.checked === true;
      if (type === "password") {
        // 密码框不回传明文（与 PyQt 探针同一口径：树界面与 %TEMP% JSON 都可能被旁观）
        if (el.value) out.val = "••••";
      } else if (type !== "file") {
        var v = el.value;
        if (typeof v === "string" && v) out.val = v.slice(0, MAX_TEXT);
      }
    } else if (tag === "TEXTAREA") {
      if (el.value) out.val = String(el.value).slice(0, MAX_TEXT);
    } else if (tag === "SELECT") {
      var opt = el.options && el.selectedIndex >= 0 ? el.options[el.selectedIndex] : null;
      if (opt) out.sel = String(opt.text || "").replace(/\s+/g, " ").trim().slice(0, MAX_TEXT);
    }

    if (tag === "IMG") {
      var src = el.getAttribute("src") || "";
      if (src) out.src = src.length > 120 ? src.slice(0, 120) + "…" : src;
      // 破图判定：有 src、已加载完、却没有解码出宽度
      if (src && el.complete && el.naturalWidth === 0) out.broken = true;
    } else if (tag === "VIDEO" || tag === "AUDIO" || tag === "SOURCE") {
      var s2 = el.getAttribute("src");
      if (s2) out.src = s2.length > 120 ? s2.slice(0, 120) + "…" : s2;
    }

    if (tag === "DETAILS") out.open = el.open === true;
    return out;
  }

  // 元素**自身**的内联声明（不含继承来的）。撤销要靠它判断
  // 「这个属性原本就写在内联里吗」：原本有 → 还原成原值；原本没有 → 直接移除，
  // 让样式回到样式表/默认（否则会把继承值钉成内联，越撤越脏）。
  function inlineDecls(el) {
    var out = {};
    var st = el.style;
    if (!st) return out;
    for (var i = 0; i < st.length; i++) {
      var p = st[i];
      out[String(p).toLowerCase()] = st.getPropertyValue(p);
    }
    return out;
  }

  // ---------------- React 源码定位 ----------------
  // dev 模式下 React 会给每个 JSX 元素记下「它是哪行源码渲染出来的」，树里直接
  // 给出「组件 · 文件:行」。两条版本路径（实测 Vite 6 + React 19.3，见 spike）：
  //  - React 18 及以下：fiber._debugSource = { fileName, lineNumber, columnNumber }，
  //    fileName 就是源文件（babel 注入），宿主直接用，无需反解。
  //  - React 19+：_debugSource 已移除；改走 fiber._debugStack（owner stack，
  //    Error 对象）——业务帧带转译模块 URL 与**产物**行列。产物行列相对 babel
  //    加工后的代码（react-refresh 前导 + JSX 展开），固定偏移修正不成立
  //    （偏移随 JSX 结构非线性变化），宿主必须用 dev server 的内嵌 sourcemap
  //    反解回源码行列（SourceMapResolver）。
  // 只读承诺：这里只读 fiber 的 dev 调试字段，不触发渲染、不改任何 React 状态；
  // 没有这些字段的元素（非 React 页面 / 生产构建）返回 null，树与静态模式完全一致。
  var _jsxCache = new WeakMap();   // DOM 元素 → 定位（元素销毁自动释放；react-refresh
                                   // 重建的元素是新键，天然取到新位置）

  // 从 owner stack 里取第一个「业务帧」：跳过 React 内部帧与 node_modules 帧。
  // V8 帧格式：`    at 函数名 (http://host/src/App.jsx:19:26)` 或
  // `    at http://host/src/App.jsx:19:26`（无函数名）。行列指向 jsxDEV() 调用点。
  function parseOwnerStack(stack) {
    var lines = String(stack || "").split("\n");
    for (var i = 0; i < lines.length; i++) {
      var ln = lines[i];
      if (ln.indexOf("react-stack-top-frame") >= 0) continue;   // Error 消息行
      if (ln.indexOf("react_stack_bottom_frame") >= 0) continue;
      if (ln.indexOf("node_modules") >= 0) continue;
      var m = ln.match(/\(([^()]+?):(\d+):(\d+)\)\s*$/) ||
              ln.match(/\bat\s+([^()\s]+):(\d+):(\d+)\s*$/);
      if (m) return { url: m[1], line: +m[2], col: +m[3] };
    }
    return null;
  }

  function jsxOf(el) {
    var cached = _jsxCache.get(el);
    if (cached !== undefined) return cached === null ? null : cached;
    var out = null;
    try {
      var keys = Object.keys(el);
      var fkey = null;
      for (var i = 0; i < keys.length; i++) {
        if (keys[i].indexOf("__reactFiber$") === 0) { fkey = keys[i]; break; }
      }
      if (fkey) {
        var fiber = el[fkey];
        if (fiber) {
          out = {};
          // 组件名：直接宿主（App / Header / …）。displayName 优先（匿名组件可被赋名）。
          try {
            var owner = fiber._debugOwner;
            var t = owner && owner.type;
            if (t) out.n = t.displayName || t.name || (typeof t === "string" ? t : "") || "";
          } catch (_) { }
          // React 18 及以下：源文件直出
          try {
            var src = fiber._debugSource;
            if (src && src.fileName) {
              out.f = String(src.fileName);
              out.l = src.lineNumber || 0;
              out.c = src.columnNumber || 0;
            }
          } catch (_) { }
          // React 19+：owner stack 业务帧（产物 URL + 产物行列，待宿主反解）
          if (!out.f) {
            try {
              if (fiber._debugStack && fiber._debugStack.stack) {
                var fr = parseOwnerStack(fiber._debugStack.stack);
                if (fr) { out.u = fr.url; out.l = fr.line; out.c = fr.col; }
              }
            } catch (_) { }
          }
          if (!out.n && !out.f && !out.u) out = null;
        }
      }
    } catch (_) { out = null; }
    _jsxCache.set(el, out === null ? null : out);
    return out;
  }

  // ---------------- Vue 定位 ----------------
  // Vue 3 与 React 不同：元素上没有可反查的 instance 属性（__vueParentComponent 是
  // DevTools 注入的，Vue 3.5 核心不挂）。可行链路是**正向遍历**（spike 实测）：
  // mount 容器带 data-v-app 属性且有 __vue_app__（app 实例）→ app._instance.subTree
  // 沿 vnode 树向下走（携带"渲染它的组件"上下文）→ 建 el→{组件名, SFC 文件} 映射。
  // 粒度是组件级：__file 是 SFC 绝对路径（Vite dev 下 compiler-sfc 注入），**没有
  // 元素级行列**——元素在模板内的位置由宿主回写时用特征匹配（标签+class+文本，
  // 全文件唯一命中才写）补上，v-for 生成的重复元素会因歧义被跳过。
  // 只读承诺：只读 instance/vnode 的公开字段，不触发渲染、不改任何 Vue 状态。
  var _vueMap = null;            // Map<el, jx>，首次枚举时一次性构建
  var _vueMapChecked = false;    // 非 Vue 页面只探测一次

  function buildVueMap() {
    var map = new Map();
    // mount 容器：Vue 的 mount() 会给容器加 data-v-app 属性（官方行为）。
    // Teleport / 多 app 场景容器不在 body 直下——找不到时降级全页扫一次。
    var containers = document.querySelectorAll("[data-v-app]");
    if (!containers.length) containers = document.querySelectorAll("body *");
    for (var ci = 0; ci < containers.length; ci++) {
      var app = containers[ci].__vue_app__;
      if (!app || !app._instance || !app._instance.subTree) continue;
      var rootInst = app._instance;
      (function visit(vnode, ownerName, ownerFile, depth) {
        if (!vnode || depth > 40) return;
        var curName = ownerName, curFile = ownerFile;
        if (vnode.type && typeof vnode.type === "object") {
          var comp = vnode.component;
          if (comp && comp.type) {
            curName = comp.type.__name || comp.type.name || curName;
            curFile = comp.type.__file || curFile;
          }
        }
        if (vnode.el && vnode.el.nodeType === 1 && (curName || curFile)) {
          map.set(vnode.el, { k: "vue", n: curName || "", f: curFile || "" });
        }
        if (vnode.component && vnode.component.subTree)
          visit(vnode.component.subTree, curName, curFile, depth + 1);
        if (Array.isArray(vnode.children))
          for (var i = 0; i < vnode.children.length; i++)
            visit(vnode.children[i], curName, curFile, depth + 1);
        if (vnode.dynamicChildren)
          for (var d = 0; d < vnode.dynamicChildren.length; d++)
            visit(vnode.dynamicChildren[d], curName, curFile, depth + 1);
      })(rootInst.subTree, rootInst.type.__name || rootInst.type.name || "",
         rootInst.type.__file || "", 0);
    }
    return map;
  }

  function vueOf(el) {
    if (_vueMapChecked && !_vueMap) return vue2Of(el);
    if (!_vueMap) {
      try { _vueMap = buildVueMap(); } catch (_) { _vueMap = new Map(); }
      _vueMapChecked = true;
    }
    var hit = _vueMap.get(el);
    return hit || vue2Of(el);
  }

  // ---------------- Vue 2 定位 ----------------
  // Vue 2 与 Vue 3 机制完全不同：dev 构建（vue-cli / webpack）给**每个组件根元素**
  // 挂 __vue__（组件实例），非组件根的普通元素没有——向上爬 DOM 找最近的组件根，
  // 用它的 $options.__file / .name 作为组件级定位。__file 是 webpack vue-loader
  // 注入的**相对路径**（如 src/App.vue），宿主侧已按工程根拼绝对路径。
  // 输出结构与 Vue 3 完全一致（k:"vue"），宿主回写复用同一 SFC 特征匹配。
  function vue2Of(el) {
    if (_vue2Disabled) return null;
    try {
      var p = el, hop = 0;
      while (p && hop < 20) {
        var inst = p.__vue__;
        if (inst && inst.$options) {
          var name = inst.$options.name || inst.$options._componentTag || "";
          var file = inst.$options.__file || "";
          if (name || file) return { k: "vue", n: name || "", f: file || "" };
        }
        p = p.parentElement;
        hop++;
      }
      // 页面完全没有 __vue__ 时（非 Vue 2 页面）一次性关闭，避免每次枚举爬树
      if (!document.querySelector("[data-v-app]") && !hasVue2Anywhere()) _vue2Disabled = true;
    } catch (_) { /* 只读探测，任何异常都放弃 */ }
    return null;
  }

  var _vue2Disabled = false;
  function hasVue2Anywhere() {
    try {
      var all = document.querySelectorAll("body *");
      for (var i = 0; i < all.length; i++)
        if (all[i].__vue__) return true;
    } catch (_) { }
    return false;
  }

  // ---------------- DOM 枚举 ----------------

  function isSvgRoot(el) {
    // <svg> 与其内部子元素都在 SVG 命名空间；按根元素判定折叠整棵子树
    return el.namespaceURI && el.namespaceURI.indexOf("svg") >= 0;
  }

  function enumNode(el, depth, inSvg) {
    if (depth > MAX_DEPTH) return null;
    nodeCount++;
    if (nodeCount > MAX_NODES) return null; // 超限剪枝，enumAll 里上报 truncated
    var kids = [];
    var children = el.children;
    // SVG 子树折叠为叶子：svg 内部（path/g/rect…）对样式回写没有价值，只产生噪声
    var foldKids = inSvg;
    if (!foldKids) {
      for (var i = 0; i < children.length; i++) {
        var c = children[i];
        if (IGNORE_TAGS[c.tagName]) continue;
        if (c.hasAttribute && c.hasAttribute("data-qscope")) continue; // 我们的 overlay
        var kn = enumNode(c, depth + 1, isSvgRoot(c));
        if (kn) kids.push(kn);
      }
      // open shadow root：内容当 host 的孩子枚举（closed 拿不到，天然不支持）
      if (el.shadowRoot) {
        var sc = el.shadowRoot.children;
        for (var si = 0; si < sc.length; si++) {
          var sc2 = sc[si];
          if (IGNORE_TAGS[sc2.tagName]) continue;
          if (sc2.hasAttribute && sc2.hasAttribute("data-qscope")) continue;
          var skn = enumNode(sc2, depth + 1, false);
          if (skn) kids.push(skn);
        }
      }
      // 同源 iframe：内容当 iframe 的孩子枚举（跨源 contentDocument 不可达，保持叶子）
      if (el.tagName === "IFRAME") {
        try {
          var idoc = el.contentDocument;
          if (idoc && idoc.body) {
            var ic = idoc.body.children;
            for (var ii = 0; ii < ic.length; ii++) {
              if (IGNORE_TAGS[ic[ii].tagName]) continue;
              var ikn = enumNode(ic[ii], depth + 1, false);
              if (ikn) kids.push(ikn);
            }
          }
        } catch (_) { /* 跨源：保持 iframe 为叶子 */ }
      }
    }
    var rect = el.getBoundingClientRect();
    var cs = window.getComputedStyle(el);
    var visible = rect.width > 0 && rect.height > 0 &&
                  cs.visibility !== "hidden" && cs.display !== "none";
    var qpath = cssPath(el);
    return {
      p: qpath,
      t: el.tagName,
      // <input> 的 type：分类要靠它区分 提交按钮 / 文本框 / 勾选框，
      // 属性面板才能给正确的段落（按钮给文字，勾选框不给字体）
      ty: (el.tagName === "INPUT") ? (el.getAttribute("type") || "text") : "",
      id: el.getAttribute("id") || "",
      c: el.getAttribute("class") || "",
      a: identityPath(el),
      x: ownText(el),
      xt: ownTextTruncated(el),
      // 文本在子元素里时的只读摘要（树标题用；面板会标明"来自子元素，不能直接改"）
      tx: ownText(el) ? "" : descendantText(el),
      il: inlineDecls(el),
      at: attrsOf(el),
      // 表单/媒体状态（禁用、只读、勾选、当前值、选中项、图片地址与破图、details 展开）
      st: stateOf(el),
      r: [Math.round(rect.x), Math.round(rect.y), Math.round(rect.width), Math.round(rect.height)],
      v: visible,
      s: {
        color: rgbToHex(cs.color),
        bg: rgbToHex(cs.backgroundColor),
        fs: parseFloat(cs.fontSize) || 0,
        ff: (cs.fontFamily || "").split(",")[0].replace(/["']/g, "").trim(),
        b: cs.fontWeight === "bold" || parseInt(cs.fontWeight, 10) >= 600,
        i: cs.fontStyle === "italic",
        // 文字对齐当前值（面板回显用）。computed 值可能是 start/end，
        // 由宿主侧统一归一到 左/中/右/两端 四档
        ta: (cs.textAlign || "").trim(),
        // 圆角当前值（取四角中的第一个值；回显用）
        br: parseFloat(cs.borderRadius) || 0,
        // 外观/层叠（OPT-028）：半透明遮罩、被压住的弹层、点不动的按钮，
        // 光看颜色字号看不出来，这几项看一眼才有判断
        op: (cs.opacity === "" ? 1 : parseFloat(cs.opacity)),
        z: (cs.zIndex === "auto" ? "" : (cs.zIndex || "")),
        cu: (cs.cursor || ""),
        bw: parseFloat(cs.borderTopWidth) || 0,
        bs: (cs.borderTopStyle || ""),
        bc: rgbToHex(cs.borderTopColor),
        // 背景图：渐变最常用（渐变色块、遮罩），url() 给原样字符串
        bi: (cs.backgroundImage || "none"),
        // 盒模型当前值（回显用；回写仍只记录用户实际改动的属性）
        mt: parseFloat(cs.marginTop) || 0,
        mr: parseFloat(cs.marginRight) || 0,
        mb: parseFloat(cs.marginBottom) || 0,
        ml: parseFloat(cs.marginLeft) || 0,
        pt: parseFloat(cs.paddingTop) || 0,
        pr: parseFloat(cs.paddingRight) || 0,
        pb: parseFloat(cs.paddingBottom) || 0,
        pl: parseFloat(cs.paddingLeft) || 0,
      },
      // 悬浮态当前值（面板回显）：只有被改过的元素才有这个键。
      // 必须放在**节点**这一层，不能塞进 s（计算样式快照）里——
      // 宿主 WebNode.Hover 是顶层 [JsonPropertyName("hv")]，塞进 s 会被
      // 反序列化静默忽略，面板上「悬浮文字/悬浮背景」永远显示空
      // （效果和回写都正常，所以这个 bug 只能靠回显发现）。
      // undefined 会被 JSON.stringify 丢掉，正好对应 C# 的可空字段。
      hv: (hoverMap[qpath] && Object.keys(hoverMap[qpath]).length)
              ? hoverMap[qpath] : undefined,
      // React 源码定位（组件名 / 源文件[React18] / 模块URL+产物行列[React19]）。
      // 非 React 页面为 undefined，JSON.stringify 直接丢弃，宿主侧可空字段。
      jx: jsxOf(el) || vueOf(el),
      k: kids,
    };
  }

  function safePagePath() {
    var raw = location.pathname || "/";
    var decoded = raw;
    try {
      for (var i = 0; i < 5; i++) {
        var next = decodeURIComponent(decoded);
        if (next === decoded) break;
        decoded = next;
      }
    } catch (_) { return ""; }
    if (/%[0-9a-f]{2}/i.test(decoded) || decoded.indexOf("\\") >= 0 || decoded.indexOf("\0") >= 0) return "";
    if (decoded === "/") return "index.html";
    if (decoded.charAt(0) !== "/") return "";
    // 目录式 URL（"/sub/"）在静态虚拟主机下就是该目录的 index.html；
    // 不归一化的话 parts 里会出现空串，整页改动都会被当成「无法安全解码」而拒绝记录。
    if (decoded.charAt(decoded.length - 1) === "/") decoded += "index.html";
    var path = decoded.slice(1);
    var parts = path.split("/");
    if (!path || parts.some(function (part) { return !part || part === "." || part === ".."; })) return "";
    return path;
  }

  function enumAll() {
    var root = document.body || document.documentElement;
    if (!root) return null;
    nodeCount = 0;
    var tree = enumNode(root, 0, false);
    return { title: document.title || "", count: countNodes(tree), tree: tree,
             page: safePagePath(), truncated: nodeCount > MAX_NODES };
  }

  function countNodes(n) {
    if (!n) return 0;
    var c = 1;
    for (var i = 0; i < n.k.length; i++) c += countNodes(n.k[i]);
    return c;
  }

  // ---------------- 高亮 overlay ----------------
  // 惰性挂载：document-created 阶段 body 尚不存在，顶层挂载会抛异常
  // 导致整个探测脚本中断（__qscope 注册不上）。首次使用时再挂。

  var ov = null;

  function ensureOverlay() {
    if (ov && ov.isConnected) return ov;
    ov = document.createElement("div");
    ov.setAttribute("data-qscope", "1"); // 枚举时排除
    // 与 Qt/WPF 统一：1.5px 虚线；悬停蓝、选中/定位粉
    ov.style.cssText = "position:fixed;pointer-events:none;display:none;z-index:2147483647;" +
                       "border:1.5px dashed #3B82F6;background:transparent;margin:0;padding:0;box-sizing:border-box;";
    var host = document.body || document.documentElement;
    if (!host) return null;
    host.appendChild(ov);
    return ov;
  }

  function showOverlay(el, color) {
    var o = ensureOverlay();
    if (!o) return;
    var r = el.getBoundingClientRect();
    if (r.width < 1 || r.height < 1) { o.style.display = "none"; return; }
    o.style.borderColor = color || "#3B82F6";   // 悬停蓝、选中/定位粉
    o.style.display = "block";
    o.style.left = (r.x - 1.5) + "px";
    o.style.top = (r.y - 1.5) + "px";
    o.style.width = (r.width + 3) + "px";
    o.style.height = (r.height + 3) + "px";
  }

  function hideOverlay() { if (ov) ov.style.display = "none"; }

  // ---------------- 拾取模式 ----------------

  var pickMode = false;
  var lastMove = 0;

  function onMouseMove(e) {
    if (!pickMode) return;
    var now = Date.now();
    if (now - lastMove < 40) return; // 节流
    lastMove = now;
    var el = document.elementFromPoint(e.clientX, e.clientY);
    if (el && el !== ov) showOverlay(el); else hideOverlay();
  }

  function stopPickEvent(e) {
    if (!pickMode) return false;
    e.preventDefault();
    e.stopPropagation();
    e.stopImmediatePropagation();
    return true;
  }

  function onClickCapture(e) {
    if (!stopPickEvent(e)) return;
    if (e.detail === 0) return; // 键盘触发的 click 不对应页面坐标
    var el = document.elementFromPoint(e.clientX, e.clientY);
    if (!el || el === ov) return;
    hideOverlay();
    send({ t: "pick", p: cssPath(el) });
  }

  function onPointerOrMouseDown(e) { stopPickEvent(e); }

  function onKeyEsc(e) {
    if (e.key === "Escape" && pickMode) setPick(false);
  }

  function setPick(on) {
    if (pickMode === on) return;
    pickMode = on;
    if (!on) hideOverlay();
    send({ t: "pickstate", on: on });
  }

  document.addEventListener("mousemove", onMouseMove, true);
  window.addEventListener("pointerdown", onPointerOrMouseDown, true);
  document.addEventListener("pointerdown", onPointerOrMouseDown, true);
  window.addEventListener("mousedown", onPointerOrMouseDown, true);
  document.addEventListener("mousedown", onPointerOrMouseDown, true);
  window.addEventListener("click", onClickCapture, true);
  document.addEventListener("click", onClickCapture, true);
  window.addEventListener("keydown", onKeyEsc, true);
  document.addEventListener("keydown", onKeyEsc, true);

  // ---------------- 滚动定位 / 高亮定位 ----------------

  function locate(path) {
    var el = resolve(path);
    if (!el) return { ok: false, err: "not found" };
    el.scrollIntoView({ block: "center", behavior: "instant" });
    showOverlay(el, "#FF3296");
    setTimeout(hideOverlay, 1600);
    return { ok: true };
  }

  // ---------------- 实时修改 ----------------

  // 允许通过样式写入的属性白名单（CSS 原生属性名）
  var SETTABLE = ["color", "background-color", "font-size", "font-family", "font-weight",
                  "font-style", "text-decoration", "margin-top", "margin-bottom",
                  "margin-left", "margin-right", "padding-top", "padding-bottom",
                  "padding-left", "padding-right", "width", "height", "text-align",
                  "border-radius", "opacity", "z-index", "cursor",
                  "border-width", "border-style", "border-color", "background-image"];

  // ---- 悬浮态（:hover）----
  // 内联 style 表达不了伪类，:hover 只能进 <style> 规则。按 cssPath 记账，
  // 每次变更整体重写这一个标签（规则数量是"被改过 hover 的元素数"，很小）。
  // 属性名带 "hover:" 前缀进来（如 hover:background-color），与宿主的
  // 改动记录 / 撤销 / 回写分流共用同一条管线，不另起炉灶。
  var hoverMap = {};

  function applyHoverStyle() {
    var el = document.getElementById("qscope-hover");
    if (!el) {
      el = document.createElement("style");
      el.id = "qscope-hover";
      el.setAttribute("data-qscope", "1");   // 与 overlay 同标记：枚举时跳过
      document.head.appendChild(el);
    }
    var rules = [];
    for (var p in hoverMap) {
      if (p.indexOf(" >>> ") >= 0) continue;   // 防御：跨文档键不是合法选择器（见 set 的拦截）
      var decls = hoverMap[p];
      var keys = Object.keys(decls);
      if (!keys.length) continue;
      var body = keys.map(function (k) { return k + ":" + decls[k]; }).join(";");
      rules.push(p + ":hover{" + body + "}");
    }
    el.textContent = rules.join("\n");
  }

  function setText(el, value) {
    for (var i = 0; i < el.childNodes.length; i++) {
      var n = el.childNodes[i];
      if (n.nodeType === 3 && n.data.trim()) { n.data = value; return true; }
    }
    return false;
  }

  function setProp(path, prop, value) {
    var el = resolve(path);
    if (!el) return { ok: false, err: "element not found: " + path };
    try {
      if (prop === "text") {
        if (!setText(el, value)) return { ok: false, err: "element has no direct text node" };
      } else if (prop.indexOf("hover:") === 0) {
        var hp = prop.slice(6);
        if (SETTABLE.indexOf(hp) < 0) return { ok: false, err: "property not settable: " + prop };
        // 跨文档元素（shadow / iframe，路径含 >>>）的悬浮态预览暂不支持：
        // :hover 规则必须注入元素所在的文档/shadowRoot 才能生效，写进主文档的
        // <style> 是非法选择器，浏览器会静默丢弃——"返回成功但没效果"比报错更糟
        if (path.indexOf(" >>> ") >= 0)
          return { ok: false, err: "悬浮态预览暂不支持 shadow/iframe 内元素（hover 规则需注入其所在文档）" };
        var hv = String(value).trim();
        // 空值 = 清除这一项悬浮声明（面板清空输入框的语义）
        if (!hv) {
          var cur = hoverMap[path];
          if (cur) { delete cur[hp]; if (!Object.keys(cur).length) delete hoverMap[path]; applyHoverStyle(); }
          return { ok: true };
        }
        var probeStyle2 = document.createElement("div").style;
        probeStyle2.setProperty(hp, hv);
        if (!probeStyle2.getPropertyValue(hp)) return { ok: false, err: "invalid CSS value for " + prop };
        var bucket = hoverMap[path] || (hoverMap[path] = {});
        bucket[hp] = hv;
        applyHoverStyle();
      } else if (SETTABLE.indexOf(prop) >= 0) {
        var probeStyle = document.createElement("div").style;
        if (!String(value).trim()) return { ok: false, err: "invalid CSS value for " + prop };
        probeStyle.setProperty(prop, value);
        if (!probeStyle.getPropertyValue(prop))
          return { ok: false, err: "invalid CSS value for " + prop };
        el.style.setProperty(prop, value);
      } else {
        return { ok: false, err: "property not settable: " + prop };
      }
    } catch (e) {
      return { ok: false, err: String(e) };
    }
    return { ok: true };
  }

  // 移除元素自身的某条内联声明（撤销用）。
  // 只允许 SETTABLE 里的属性：撤销不能变成"随便删页面上的东西"的后门。
  function unsetProp(path, prop) {
    var el = resolve(path);
    if (!el) return { ok: false, err: "element not found: " + path };
    if (prop.indexOf("hover:") === 0) {
      // 撤销悬浮态 = 从记账表里删掉这一项；没有就直接算成功
      var hp = prop.slice(6);
      var cur = hoverMap[path];
      if (cur) { delete cur[hp]; if (!Object.keys(cur).length) delete hoverMap[path]; applyHoverStyle(); }
      return { ok: true };
    }
    if (SETTABLE.indexOf(prop) < 0) return { ok: false, err: "property not settable: " + prop };
    try {
      el.style.removeProperty(prop);
    } catch (e) {
      return { ok: false, err: String(e) };
    }
    return { ok: true };
  }

  // 面板要显示/修改的属性（白名单，避免把整个标签的属性都倒出来）。
  // class 是 React 工程改样式的常用入口（className 回写走 JsxPatcher）；
  // 注意 React 元素上 setAttribute 的实时效果会被组件重渲染覆盖——
  // 持久生效要保存回写源码，面板里已说明。
  var ATTR_REPORT = ["placeholder", "alt", "href", "target", "title", "name", "type", "class"];
  var ATTR_SETTABLE = ["placeholder", "alt", "href", "target", "title", "name", "class"];

  function attrsOf(el) {
    var out = {};
    for (var i = 0; i < ATTR_REPORT.length; i++) {
      var k = ATTR_REPORT[i];
      var v = el.getAttribute(k);
      if (v !== null) out[k] = v;
    }
    return out;
  }

  function setAttrProp(path, attr, value) {
    var el = resolve(path);
    if (!el) return { ok: false, err: "element not found: " + path };
    // 白名单：属性改动要能原样写回源码，只能放开"纯字符串属性"；
    // type/value/checked 这类会改变控件语义或运行时状态的不放开
    if (ATTR_SETTABLE.indexOf(attr) < 0) return { ok: false, err: "attribute not settable: " + attr };
    try {
      el.setAttribute(attr, value);
    } catch (e) {
      return { ok: false, err: String(e) };
    }
    return { ok: true };
  }

  // ---------------- 通信 ----------------

  function send(msg) {
    try { window.chrome.webview.postMessage(msg); } catch (e) { /* 非 WebView2 环境 */ }
  }

  window.__qscope = {
    enum: enumAll,
    locate: locate,
    set: setProp,
    setattr: setAttrProp,
    unset: unsetProp,
    pick: setPick,
    path: cssPath,
    resolve: resolve,
  };

  // ---- 页面错误转发 ----
  // 审查别人的界面时，页面自己的报错是最重要的线索：console.error / 未捕获异常 /
  // 被拒绝的 Promise 直接转给宿主日志。只转 error 级（log/warn 太吵）；
  // 500ms 内同文本去重（onerror 连环触发会把日志刷穿）。
  var _lastErr = { line: "", at: 0 };
  function reportError(kind, msg) {
    try {
      var now = Date.now();
      var line = "[" + kind + "] " + msg;
      if (line === _lastErr.line && now - _lastErr.at < 500) return;
      _lastErr = { line: line, at: now };
      send({ t: "log", m: line });
    } catch (_) { }
  }
  window.addEventListener("error", function (e) {
    reportError("页面异常", (e.message || "unknown") + " @"
      + (e.filename ? e.filename.split("/").pop() : "?") + ":" + (e.lineno || 0));
  });
  window.addEventListener("unhandledrejection", function (e) {
    reportError("Promise 拒绝", String(e && e.reason || e));
  });
  (function () {
    var orig = console.error;
    console.error = function () {
      try {
        var parts = [];
        for (var i = 0; i < arguments.length; i++) parts.push(String(arguments[i]));
        reportError("console.error", parts.join(" "));
      } catch (_) { }
      return orig.apply(console, arguments);
    };
  })();

  send({ t: "ready" });

  } catch (e) {
    // 探测脚本任何异常都不能无声消失：把错误暴露给宿主诊断
    try {
      window.__qscopeErr = String(e && e.stack || e);
      send({ t: "log", m: "probe 初始化失败: " + e });
    } catch (_) { }
  }
})();
