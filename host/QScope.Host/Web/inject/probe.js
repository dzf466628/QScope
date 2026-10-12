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
  try {

  var IGNORE_TAGS = { SCRIPT: 1, STYLE: 1, META: 1, LINK: 1, TITLE: 1,
                      HEAD: 1, NOSCRIPT: 1, TEMPLATE: 1, BASE: 1 };
  var MAX_DEPTH = 14;
  var MAX_TEXT = 80;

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
  function cssPath(el) {
    if (el === document.documentElement) return "html";
    if (el === document.body) return "body";
    var parts = [];
    var cur = el;
    while (cur && cur.nodeType === 1 && cur !== document.body) {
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
    parts.unshift("body");
    return parts.join(" > ");
  }

  function resolve(path) {
    if (path === "html") return document.documentElement;
    try {
      // :nth-of-type 的 CSS 选择器语义与我们的生成规则一致
      return document.querySelector(path);
    } catch (e) {
      return null;
    }
  }

  function ownText(el) {
    var out = "";
    for (var i = 0; i < el.childNodes.length; i++) {
      var n = el.childNodes[i];
      if (n.nodeType === 3) {
        var t = n.data.replace(/\s+/g, " ").trim();
        if (t) out += (out ? " " : "") + t;
        if (out.length > MAX_TEXT) break;
      }
    }
    return out.slice(0, MAX_TEXT);
  }

  // ---------------- DOM 枚举 ----------------

  function enumNode(el, depth) {
    if (depth > MAX_DEPTH) return null;
    var kids = [];
    var children = el.children;
    for (var i = 0; i < children.length; i++) {
      var c = children[i];
      if (IGNORE_TAGS[c.tagName]) continue;
      if (c.hasAttribute && c.hasAttribute("data-qscope")) continue; // 我们的 overlay
      var kn = enumNode(c, depth + 1);
      if (kn) kids.push(kn);
    }
    var rect = el.getBoundingClientRect();
    var cs = window.getComputedStyle(el);
    var visible = rect.width > 0 && rect.height > 0 &&
                  cs.visibility !== "hidden" && cs.display !== "none";
    return {
      p: cssPath(el),
      t: el.tagName,
      id: el.id || "",
      c: (typeof el.className === "string") ? el.className : "",
      x: ownText(el),
      r: [Math.round(rect.x), Math.round(rect.y), Math.round(rect.width), Math.round(rect.height)],
      v: visible,
      s: {
        color: rgbToHex(cs.color),
        bg: rgbToHex(cs.backgroundColor),
        fs: parseFloat(cs.fontSize) || 0,
        ff: (cs.fontFamily || "").split(",")[0].replace(/["']/g, "").trim(),
        b: cs.fontWeight === "bold" || parseInt(cs.fontWeight, 10) >= 600,
        i: cs.fontStyle === "italic",
      },
      k: kids,
    };
  }

  function enumAll() {
    var root = document.body || document.documentElement;
    if (!root) return null;
    var tree = enumNode(root, 0);
    return { title: document.title || "", count: countNodes(tree), tree: tree };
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
    ov.style.cssText = "position:fixed;pointer-events:none;display:none;z-index:2147483647;" +
                       "border:2px solid #FF3296;background:rgba(255,50,150,.10);margin:0;padding:0;";
    var host = document.body || document.documentElement;
    if (!host) return null;
    host.appendChild(ov);
    return ov;
  }

  function showOverlay(el) {
    var o = ensureOverlay();
    if (!o) return;
    var r = el.getBoundingClientRect();
    if (r.width < 1 || r.height < 1) { o.style.display = "none"; return; }
    o.style.display = "block";
    o.style.left = (r.x - 2) + "px";
    o.style.top = (r.y - 2) + "px";
    o.style.width = (r.width + 4) + "px";
    o.style.height = (r.height + 4) + "px";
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

  function onClickCapture(e) {
    if (!pickMode) return;
    e.preventDefault();
    e.stopPropagation();
    var el = document.elementFromPoint(e.clientX, e.clientY);
    if (!el || el === ov) return;
    hideOverlay();
    send({ t: "pick", p: cssPath(el) });
  }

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
  document.addEventListener("click", onClickCapture, true);
  document.addEventListener("keydown", onKeyEsc, true);

  // ---------------- 滚动定位 / 高亮定位 ----------------

  function locate(path) {
    var el = resolve(path);
    if (!el) return { ok: false, err: "not found" };
    el.scrollIntoView({ block: "center", behavior: "instant" });
    showOverlay(el);
    setTimeout(hideOverlay, 1600);
    return { ok: true };
  }

  // ---------------- 实时修改 ----------------

  // 允许通过样式写入的属性白名单（CSS 原生属性名）
  var SETTABLE = ["color", "background-color", "font-size", "font-family", "font-weight",
                  "font-style", "text-decoration", "margin-top", "margin-bottom",
                  "margin-left", "margin-right", "padding-top", "padding-bottom",
                  "padding-left", "padding-right", "width", "height", "text-align",
                  "border-radius", "opacity"];

  function setText(el, value) {
    // 只替换第一个非空直接文本节点，保留子元素结构；没有则整体 textContent
    for (var i = 0; i < el.childNodes.length; i++) {
      var n = el.childNodes[i];
      if (n.nodeType === 3 && n.data.trim()) { n.data = value; return; }
    }
    el.textContent = value;
  }

  function setProp(path, prop, value) {
    var el = resolve(path);
    if (!el) return { ok: false, err: "element not found: " + path };
    try {
      if (prop === "text") {
        setText(el, value);
      } else if (SETTABLE.indexOf(prop) >= 0) {
        el.style.setProperty(prop, value);
      } else {
        return { ok: false, err: "property not settable: " + prop };
      }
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
    pick: setPick,
    path: cssPath,
  };

  send({ t: "ready" });

  } catch (e) {
    // 探测脚本任何异常都不能无声消失：把错误暴露给宿主诊断
    try {
      window.__qscopeErr = String(e && e.stack || e);
      send({ t: "log", m: "probe 初始化失败: " + e });
    } catch (_) { }
  }
})();
