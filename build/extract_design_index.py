# Copyright (C) 2026 dudu <https://duadu.cc>
# SPDX-License-Identifier: GPL-3.0-or-later
"""生成设计系统索引（agent/design-md/index.json）。

为什么要有这个脚本：
- 上游 awesome-design-md 只有 Markdown（README 分类表 + 每品牌 DESIGN.md），
  运行时不解析 Markdown——UI 与 MCP 工具都只读这个预生成的 index.json；
- 构建期一次性生成并提交进库：离线可用、解析失败会在构建期暴露（不静默产生空索引）。

用法：python build/extract_design_index.py
数据来源固定为 agent/design-md/SOURCE-README.md（上游 README 快照）。

硬规矩（缺一条就报错退出，不产出半成品）：
- 解析不到任何分类 / 任何品牌 → 退出码 1；
- README 与目录双向不匹配的条目全部打印，构建者可判断是否接受。
"""
from __future__ import annotations

import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
LIB = ROOT / "agent" / "design-md"
README = LIB / "SOURCE-README.md"
OUT = LIB / "index.json"

# 随包剔除：明确不适合随商业软件分发的条目（博彩等）。加条目请写在这里并说明原因。
EXCLUDE = {
    "1win": "在线博彩平台，不适合随软件分发",
}

# 上游 README 漏列但目录存在的条目，人工指定分类（避免落进「其他」）
SLUG_CATEGORY = {"slack": "Productivity & SaaS"}

# 官网（详情卡里显示、可点开）。DESIGN.md 正文没有官网链接、slug 也不总等于域名，
# 所以一次性人工核对写死；新增品牌时补一行。
SLUG_URL = {
    "airbnb": "airbnb.com", "airtable": "airtable.com", "aljazeera": "aljazeera.com",
    "apple": "apple.com", "binance": "binance.com", "bmw": "bmw.com",
    "bmw-m": "bmw-m.com", "bugatti": "bugatti.com", "cal": "cal.com",
    "claude": "claude.ai", "clay": "clay.com", "clickhouse": "clickhouse.com",
    "cohere": "cohere.com", "coinbase": "coinbase.com", "composio": "composio.dev",
    "cursor": "cursor.com", "dell-1996": "dell.com", "dji": "dji.com",
    "elevenlabs": "elevenlabs.io", "expo": "expo.dev", "ferrari": "ferrari.com",
    "figma": "figma.com", "framer": "framer.com", "hashicorp": "hashicorp.com",
    "hp": "hp.com", "ibm": "ibm.com", "intercom": "intercom.com",
    "jobright": "jobright.ai", "kraken": "kraken.com", "lamborghini": "lamborghini.com",
    "linear.app": "linear.app", "lovable": "lovable.dev", "mastercard": "mastercard.com",
    "mercury": "mercury.com", "meta": "meta.com", "minimax": "minimax.io",
    "mintlify": "mintlify.com", "miro": "miro.com", "mistral.ai": "mistral.ai",
    "mongodb": "mongodb.com", "mydealz": "mydealz.de", "nerdwallet": "nerdwallet.com",
    "nike": "nike.com", "nintendo-2001": "nintendo.com", "notion": "notion.so",
    "nvidia": "nvidia.com", "ollama": "ollama.com", "opencode.ai": "opencode.ai",
    "oracle": "oracle.com", "oura": "ouraring.com", "pinterest": "pinterest.com",
    "playstation": "playstation.com", "posthog": "posthog.com", "raycast": "raycast.com",
    "renault": "renault.com", "replicate": "replicate.com", "resend": "resend.com",
    "revolut": "revolut.com", "runwayml": "runwayml.com", "sanity": "sanity.io",
    "sap": "sap.com", "sentry": "sentry.io", "shopify": "shopify.com",
    "slack": "slack.com", "spacex": "spacex.com", "spotify": "spotify.com",
    "starbucks": "starbucks.com", "stripe": "stripe.com", "supabase": "supabase.com",
    "superhuman": "superhuman.com", "tesla": "tesla.com", "theverge": "theverge.com",
    "together.ai": "together.ai", "uber": "uber.com", "vodafone": "vodafone.com",
    "vercel": "vercel.com", "voltagent": "voltagent.dev", "warp": "warp.dev", "webflow": "webflow.com",
    "wired": "wired.com", "wise": "wise.com", "x.ai": "x.ai", "zapier": "zapier.com",
}

# README 结构：`### 分类` + `- [**名称**](https://getdesign.md/<slug>/design-md) - 描述`
RE_HEAD = re.compile(r"^###\s+(.+?)\s*$")
RE_ITEM = re.compile(
    r"^- \[\*\*(.+?)\*\*\]\(https://getdesign\.md/([^/]+)/design-md\)\s*-\s*(.+)$")
RE_SKIP_SECTION = {"How to Use"}

RE_HEX = re.compile(r"#[0-9A-Fa-f]{6}\b")
# 字体在各 DESIGN.md 里是 YAML 风格：fontFamily: "Copernicus, Tiempos Headline, serif"
# （也兼容 CSS 的 font-family:）。取第一个字体名即可，卡片只显示一个代表字体。
RE_FONT = re.compile(r"font[Ff]amily|font-family")
RE_FONT_VAL = re.compile(r"font[Ff]amily\s*[:：]\s*\"?([^\"\n,]+)|font-family\s*[:：]\s*([A-Za-z0-9 \-]+)")
RE_DO = re.compile(r"^[-*]\s+(?:✅|Do|DO)?\s*(.+)$")


def norm(slug: str) -> str:
    """slug 归一化：linear.app ↔ linear、mistral.ai ↔ mistral。"""
    return re.sub(r"[.\-_]", "", slug.lower())


def parse_readme() -> list[dict]:
    """[{'category': str, 'name': str, 'slug': str, 'tagline': str}]"""
    items: list[dict] = []
    category = ""
    for line in README.read_text(encoding="utf-8").splitlines():
        m = RE_HEAD.match(line)
        if m:
            category = m.group(1).strip()
            continue
        if not category or category in RE_SKIP_SECTION:
            continue
        m = RE_ITEM.match(line.strip())
        if m:
            items.append({
                "category": category,
                "name": m.group(1).strip(),
                "slug": m.group(2).strip(),
                "tagline": m.group(3).strip(),
            })
    return items


def extract_tokens(md: Path) -> tuple[list[str], str, list[str]]:
    """从 DESIGN.md 取 (色板前 3 色, 字体名, Do's & Don'ts 前 3 条)。"""
    text = md.read_text(encoding="utf-8", errors="replace")
    colors: list[str] = []
    for c in RE_HEX.findall(text):
        if c.upper() not in (x.upper() for x in colors):
            colors.append(c.upper())
        if len(colors) >= 3:
            break
    font = ""
    m = RE_FONT_VAL.search(text)
    if m:
        font = (m.group(1) or m.group(2) or "").strip().rstrip(",").strip("'\"").strip()
    dos: list[str] = []
    # Do's & Don'ts 章节：从标题行之后，取列表项前 3 条
    lines = text.splitlines()
    for i, line in enumerate(lines):
        if re.match(r"^#{1,3}\s*.*Do'?s?\s*(&|and)\s*Don'?ts?", line, re.I):
            for nxt in lines[i + 1:i + 40]:
                m = RE_DO.match(nxt.strip())
                if m and len(m.group(1)) > 3:
                    dos.append(m.group(1).strip()[:120])
                if len(dos) >= 3:
                    break
            break
    return colors, font, dos


RE_YAML_LEVEL = re.compile(r"^\s{2}([a-z0-9\-]+):\s*$")
RE_YAML_FIELD = re.compile(r"^\s{4}(\w+):\s*\"?'?([^\"'\n]+)\"?'?\s*$")
RE_ROUNDED = re.compile(r"^rounded://s*$")
RE_ROUNDED_ITEM = re.compile(r"^\s{2}([a-z0-9\-]+):\s*(\d+)px")


def extract_typography(text: str) -> dict:
    """从 typography: 块里取"标题"与"正文"两级的字号/字重/行高/字距。

    标题选 display-* 里第一个（通常是最大字号），没有 display 就取 heading-*，
    再没有就取任意第一个层级；正文优先 body / text / paragraph。
    """
    lines = text.splitlines()
    levels: dict[str, dict] = {}
    in_typo = False
    cur = ""
    for line in lines:
        if re.match(r"^typography:\s*$", line):
            in_typo = True
            continue
        if in_typo:
            if line.strip() and not line.startswith(" "):
                break                      # 离开 typography 块
            m = RE_YAML_LEVEL.match(line)
            if m:
                cur = m.group(1)
                levels[cur] = {}
                continue
            m = RE_YAML_FIELD.match(line)
            if m and cur:
                levels[cur][m.group(1)] = m.group(2).strip()
    heading_key = next((k for k in levels if k.startswith("display")), None)
    if heading_key is None:
        heading_key = next((k for k in levels if k.startswith("heading")), None)
    if heading_key is None and levels:
        heading_key = next(iter(levels))
    body_key = next((k for k in ("body", "text", "paragraph", "body-md") if k in levels), None)

    def pick(key: str | None) -> dict:
        d = levels.get(key or "", {})
        return {
            "font": d.get("fontFamily", "").split(",")[0].strip(),
            "size": d.get("fontSize", ""),
            "weight": d.get("fontWeight", ""),
            "lineHeight": d.get("lineHeight", ""),
            "letterSpacing": d.get("letterSpacing", ""),
        }

    return {"heading": pick(heading_key), "body": pick(body_key)} if levels else {}


def extract_radius(text: str) -> dict:
    """rounded: 块里的 md / lg（按钮与卡片最常用）。缺失时给 8 / 12。"""
    out = {"md": 8, "lg": 12}
    in_block = False
    for line in text.splitlines():
        if RE_ROUNDED.match(line):
            in_block = True
            continue
        if in_block:
            if line.strip() and not line.startswith(" "):
                break
            m = RE_ROUNDED_ITEM.match(line)
            if m and m.group(1) in out:
                out[m.group(1)] = int(m.group(2))
    return out


def main() -> int:
    if not README.exists():
        print(f"缺少上游 README 快照：{README}", file=sys.stderr)
        return 1
    entries = parse_readme()
    if not entries:
        print("README 里没解析出任何品牌条目——上游格式变了，停止生成。", file=sys.stderr)
        return 1

    dirs = {d.name for d in LIB.iterdir() if d.is_dir()}
    by_norm = {norm(d): d for d in dirs}

    categories: list[str] = []
    items: list[dict] = []
    matched: set[str] = set()
    excluded: list[str] = []
    for e in entries:
        slug = by_norm.get(norm(e["slug"]))
        if slug is None:
            continue
        matched.add(slug)
        if slug in EXCLUDE:
            excluded.append(f"{slug}（{EXCLUDE[slug]}）")
            continue
        md = LIB / slug / "DESIGN.md"
        colors, font, dos = extract_tokens(md)
        text = md.read_text(encoding="utf-8", errors="replace")
        typo = extract_typography(text)
        radius = extract_radius(text)
        if e["category"] not in categories:
            categories.append(e["category"])
        items.append({
            "slug": slug,
            "name": e["name"],
            "category": e["category"],
            "tagline": e["tagline"],
            "colors": colors,
            "font": font,
            "dos": dos,
            "url": SLUG_URL.get(slug, ""),
            **({"typography": typo} if typo else {}),
            **({"radius": radius} if radius else {}),
        })

    # 目录有、README 没列：没有分类与 tagline，归入「其他」，tagline 取缺失说明
    orphan = sorted(dirs - matched)
    for slug in orphan:
        if slug in EXCLUDE:
            excluded.append(f"{slug}（{EXCLUDE[slug]}）")
            continue
        md = LIB / slug / "DESIGN.md"
        colors, font, dos = extract_tokens(md)
        text = md.read_text(encoding="utf-8", errors="replace")
        typo = extract_typography(text)
        radius = extract_radius(text)
        cat = SLUG_CATEGORY.get(slug, "其他")
        if cat not in categories:
            categories.append(cat)
        items.append({
            "slug": slug,
            "name": slug,
            "category": cat,
            "tagline": "（上游 README 未列出，风格见文档）",
            "colors": colors,
            "font": font,
            "dos": dos,
            "url": SLUG_URL.get(slug, ""),
            **({"typography": typo} if typo else {}),
            **({"radius": radius} if radius else {}),
        })

    unmatched_readme = [f"{e['name']}({e['slug']})" for e in entries
                        if norm(e["slug"]) not in by_norm]

    index = {
        "source": {
            "repo": "VoltAgent/awesome-design-md",
            "commit": "3b605329240ce735b510037cca322f1831fdd7f8",
            "license": "MIT",
        },
        "categories": categories,
        "items": items,
    }
    OUT.write_text(json.dumps(index, ensure_ascii=False, indent=1) + "\n", encoding="utf-8")

    print(f"分类 {len(categories)} 个：{' / '.join(categories)}")
    print(f"条目 {len(items)} 个；剔除 {len(excluded)} 个")
    for x in excluded:
        print(f"  剔除：{x}")
    if unmatched_readme:
        print(f"README 有、目录没有（已跳过）：{'、'.join(unmatched_readme)}")
    if orphan:
        print(f"目录有、README 没列（归入「其他」）：{'、'.join(orphan)}")
    no_url = [i["slug"] for i in items if not i["url"]]
    if no_url:
        print(f"缺少官网（需在 SLUG_URL 补）：{'、'.join(no_url)}")
    print(f"已写入 {OUT.relative_to(ROOT)}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
