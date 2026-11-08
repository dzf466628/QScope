// 复杂夹具的脚本：动态插节点 + 自定义元素（Shadow DOM）
// 目的：验证 QScope 能枚举脚本生成的内容，但**不把它们写回源码**。
(function () {
  "use strict";

  var seed = ["脚本生成的告警", "脚本生成的提示", "脚本生成的日志"];

  function renderList() {
    var host = document.getElementById("dynamicList");
    if (!host) return;
    host.innerHTML = "";
    seed.forEach(function (text, i) {
      var li = document.createElement("li");
      li.id = "dynamicItem" + (i + 1);
      li.className = "dynamic-item";
      li.textContent = text;
      host.appendChild(li);
    });
  }

  document.addEventListener("DOMContentLoaded", function () {
    renderList();

    var btn = document.getElementById("btnAddDynamic");
    if (btn) {
      btn.addEventListener("click", function () {
        seed.push("运行时新增第 " + (seed.length + 1) + " 条");
        renderList();
      });
    }
  });

  // 自定义元素：内部结构在 Shadow DOM 里
  if (window.customElements && !customElements.get("x-status-panel")) {
    customElements.define(
      "x-status-panel",
      class extends HTMLElement {
        constructor() {
          super();
          var root = this.attachShadow({ mode: "open" });
          root.innerHTML =
            '<div class="panel" part="panel">' +
            '  <h3 id="shadowTitle">服务状态</h3>' +
            '  <ul id="shadowList">' +
            '    <li id="shadowItem1" style="color:#059669">API 正常</li>' +
            '    <li id="shadowItem2" style="color:#d97706">队列积压 12</li>' +
            '    <li id="shadowItem3" style="color:#dc2626">打包失败 7</li>' +
            "  </ul>" +
            "</div>";
        }
      }
    );
  }
})();
