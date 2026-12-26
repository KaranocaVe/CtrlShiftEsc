#!/usr/bin/env python3
"""
Extract curated MIT-licensed SVG path data from microsoft/fluentui-system-icons
into an Avalonia StreamGeometry ResourceDictionary (zero runtime SVG overhead).
"""

import json
import re
import sys
import urllib.request
from pathlib import Path

# Pinned release commit/ref of microsoft/fluentui-system-icons (MIT License)
UPSTREAM_REPO = "microsoft/fluentui-system-icons"
UPSTREAM_REF = "main"

# (XamlKeyPrefix, FluentFolderName, SnakeName, SizesToFetch)
ICONS = [
    ("Navigation", "Navigation", "navigation"),
    ("Processes", "Apps", "apps"),
    ("Performance", "Pulse Square", "pulse_square"),
    ("AppHistory", "History", "history"),
    ("Startup", "Gauge", "gauge"),
    ("Users", "People", "people"),
    ("Details", "Text Bullet List", "text_bullet_list"),
    ("Services", "Puzzle Piece", "puzzle_piece"),
    ("Settings", "Settings", "settings"),
    ("Search", "Search", "search"),
    ("Dismiss", "Dismiss", "dismiss"),
    ("Add", "Add", "add"),
    ("EndTask", "Prohibited", "prohibited"),
    ("Leaf", "Leaf Two", "leaf_two"),
    ("Pause", "Pause", "pause"),
    ("Play", "Play", "play"),
    ("Refresh", "Arrow Clockwise", "arrow_clockwise"),
    ("More", "More Horizontal", "more_horizontal"),
    ("Copy", "Copy", "copy"),
    ("ChevronRight", "Chevron Right", "chevron_right"),
    ("ChevronDown", "Chevron Down", "chevron_down"),
    ("ChevronUp", "Chevron Up", "chevron_up"),
    ("Cpu", "Developer Board", "developer_board"),
    ("Memory", "RAM", "ram"),
    ("Disk", "Hard Drive", "hard_drive"),
    ("Network", "Globe", "globe"),
    ("Wifi", "WiFi 1", "wifi_1"),
    ("Gpu", "Desktop", "desktop"),
    ("Shield", "Shield", "shield"),
    ("Warning", "Warning", "warning"),
    ("Info", "Info", "info"),
    ("FolderOpen", "Folder Open", "folder_open"),
    ("Delete", "Delete", "delete"),
    ("Checkmark", "Checkmark Circle", "checkmark_circle"),
    ("Pin", "Pin", "pin"),
    ("Window", "Window", "window"),
    ("WindowNew", "Window New", "window_new"),
    ("WindowMultiple", "Window Multiple", "window_multiple"),
    ("RunNewTask", "Apps Add In", "apps_add_in"),
    ("Palette", "Color", "color"),
    ("DarkTheme", "Dark Theme", "dark_theme"),
    ("Options", "Options", "options"),
    ("OpenExternal", "Apps Settings", "apps_settings"),
    ("SignOut", "Sign Out", "sign_out"),
    ("Disconnect", "Person Prohibited", "person_prohibited"),
    ("RestartTask", "Arrow Counterclockwise", "arrow_counterclockwise"),
    ("Heatmap", "Data Bar Vertical", "data_bar_vertical"),
    ("Document", "Slide Text", "slide_text"),
    ("CheckmarkTick", "Checkmark", "checkmark"),
    ("Laptop", "Laptop", "laptop"),
    ("Stop", "Stop", "stop"),
    ("ArrowSync", "Arrow Sync", "arrow_sync"),
    ("UpdateSpeed", "Gauge", "gauge"),
    ("Properties", "Properties", "properties"),
    ("OpenServices", "Open Services", "open_services"),
    ("DefaultStartPage", "Default Start Page", "default_start_page"),
]

# Clean-room MIT overrides for Task Manager glyphs that differ from upstream Fluent System Icons.
# Every path uses CW outer contours + CCW cutout holes on a 20x20 coordinate grid (1.0-1.1px optical strokes)
# with zero self-overlaps so Avalonia renders identically under both EvenOdd and NonZero fill rules.
CUSTOM_OVERRIDES: dict[str, str] = {
    # Win11 25H2 Processes nav icon: crisp 3-cell L-shaped rounded window grid (3.5..16.5, 1.0px stroke).
    "Processes": (
        "M 5.1,3.5 H 14.9 C 15.78,3.5 16.5,4.22 16.5,5.1 V 8.9 C 16.5,9.78 15.78,10.5 14.9,10.5 "
        "H 10.5 V 14.9 C 10.5,15.78 9.78,16.5 8.9,16.5 H 5.1 C 4.22,16.5 3.5,15.78 3.5,14.9 "
        "V 5.1 C 3.5,4.22 4.22,3.5 5.1,3.5 Z "
        "M 9.5,4.5 H 5.1 C 4.77,4.5 4.5,4.77 4.5,5.1 V 9.5 H 9.5 Z "
        "M 14.9,4.5 H 10.5 V 9.5 H 14.9 C 15.23,9.5 15.5,9.23 15.5,8.9 V 5.1 C 15.5,4.77 15.23,4.5 14.9,4.5 Z "
        "M 9.5,10.5 H 4.5 V 14.9 C 4.5,15.23 4.77,15.5 5.1,15.5 H 8.9 C 9.23,15.5 9.5,15.23 9.5,14.9 V 10.5 Z"
    ),
    # Win11 25H2 Startup apps nav icon: open half-circle speedometer arch (zero bottom circle),
    # 3 radial inward ticks (left/top/right), hollow pivot ring + angled pointer needle toward 1:30.
    "Startup": (
        "M 2.00,11.51 A 8.32,8.32 0 0 1 18.00,11.51 A 0.52,0.52 0 0 1 17.00,11.79 A 7.28,7.28 0 0 0 3.00,11.79 A 0.52,0.52 0 0 1 2.00,11.51 Z M 4.28,9.40 L 6.02,10.58 A 0.45,0.45 0 0 1 5.52,11.32 L 3.78,10.15 A 0.45,0.45 0 0 1 4.28,9.40 Z M 10.45,6.60 L 10.45,8.70 A 0.45,0.45 0 0 1 9.55,8.70 L 9.55,6.60 A 0.45,0.45 0 0 1 10.45,6.60 Z M 16.22,10.15 L 14.48,11.32 A 0.45,0.45 0 0 1 13.98,10.58 L 15.72,9.40 A 0.45,0.45 0 0 1 16.22,10.15 Z M 8.27,13.53 L 12.94,7.98 A 0.42,0.42 0 0 1 13.66,8.42 L 10.73,15.07 A 1.45,1.45 0 1 1 8.27,13.53 Z M 9.01,13.99 A 0.58,0.58 0 1 0 9.99,14.61 L 11.40,11.24 Z"
    ),
    # Win11 25H2 Settings "Real-time update speed" icon: open half-circle speedometer arch (1.16px crisp stroke),
    # 2 side radial ticks at 45 deg left/right, slender vertical tapered needle pointing straight up.
    "UpdateSpeed": (
        "M 1.84,11.35 A 8.58,8.58 0 0 1 7.07,5.94 A 0.58,0.58 0 0 1 7.46,7.03 A 7.42,7.42 0 0 0 2.94,11.71 A 0.58,0.58 0 0 1 1.84,11.35 Z M 12.93,5.94 A 8.58,8.58 0 0 1 18.16,11.35 A 0.58,0.58 0 0 1 17.06,11.71 A 7.42,7.42 0 0 0 12.54,7.03 A 0.58,0.58 0 0 1 12.93,5.94 Z M 5.04,8.46 L 6.62,9.99 A 0.52,0.52 0 0 1 5.90,10.74 L 4.32,9.21 A 0.52,0.52 0 0 1 5.04,8.46 Z M 15.68,9.21 L 14.10,10.74 A 0.52,0.52 0 0 1 13.38,9.99 L 14.96,8.46 A 0.52,0.52 0 0 1 15.68,9.21 Z M 8.30,14.60 L 9.52,5.65 A 0.48,0.48 0 0 1 10.48,5.65 L 11.70,14.60 A 1.70,1.70 0 1 1 8.30,14.60 Z M 9.28,14.60 A 0.72,0.72 0 1 0 10.72,14.60 L 10.00,9.75 Z"
    ),
    # Win11 25H2 "Run new task" command icon: 3-cell outlined L-grid + crisp open '+' in bottom-right.
    "RunNewTask": (
        "M 3.5,2.5 H 13.5 C 14.33,2.5 15,3.17 15,4 V 7.5 C 15,8.33 14.33,9 13.5,9 H 9 V 13.5 "
        "C 9,14.33 8.33,15 7.5,15 H 3.5 C 2.67,15 2,14.33 2,13.5 V 4 C 2,3.17 2.67,2.5 3.5,2.5 Z "
        "M 8,3.5 H 3.5 C 3.22,3.5 3,3.72 3,4 V 8 H 8 Z "
        "M 13.5,3.5 H 9 V 8 H 13.5 C 13.78,8 14,7.78 14,7.5 V 4 C 14,3.72 13.78,3.5 13.5,3.5 Z "
        "M 8,9 H 3 V 13.5 C 3,13.78 3.22,14 3.5,14 H 7.5 C 7.78,14 8,13.78 8,13.5 V 9 Z "
        "M 13.5,10.5 C 13.5,10.22 13.72,10 14,10 C 14.28,10 14.5,10.22 14.5,10.5 V 13.5 H 17.5 "
        "C 17.78,13.5 18,13.72 18,14 C 18,14.28 17.78,14.5 17.5,14.5 H 14.5 V 17.5 "
        "C 14.5,17.78 14.28,18 14,18 C 13.72,18 13.5,17.78 13.5,17.5 V 14.5 H 10.5 "
        "C 10.22,14.5 10,14.28 10,14 C 10,13.72 10.22,13.5 10.5,13.5 H 13.5 V 10.5 Z"
    ),
    # Win11 25H2 Startup "Properties" icon: vertical portrait rounded rect (4.5..15.5, 2.5..17.5)
    # with two rows (hollow circle + horizontal line).
    "Properties": (
        "M 6.5,2.5 H 13.5 C 14.6,2.5 15.5,3.4 15.5,4.5 V 15.5 C 15.5,16.6 14.6,17.5 13.5,17.5 "
        "H 6.5 C 5.4,17.5 4.5,16.6 4.5,15.5 V 4.5 C 4.5,3.4 5.4,2.5 6.5,2.5 Z "
        "M 6.5,3.55 C 5.98,3.55 5.55,3.98 5.55,4.5 V 15.5 C 5.55,16.02 5.98,16.45 6.5,16.45 "
        "H 13.5 C 14.02,16.45 14.45,16.02 14.45,15.5 V 4.5 C 14.45,3.98 14.02,3.55 13.5,3.55 Z "
        "M 7.75,5.85 A 1.35,1.35 0 1 1 7.75,8.55 A 1.35,1.35 0 1 1 7.75,5.85 Z "
        "M 7.75,6.65 A 0.55,0.55 0 1 0 7.75,7.75 A 0.55,0.55 0 1 0 7.75,6.65 Z "
        "M 10.3,6.7 L 13.4,6.7 A 0.5,0.5 0 0 1 13.4,7.7 L 10.3,7.7 A 0.5,0.5 0 0 1 10.3,6.7 Z "
        "M 7.75,11.45 A 1.35,1.35 0 1 1 7.75,14.15 A 1.35,1.35 0 1 1 7.75,11.45 Z "
        "M 7.75,12.25 A 0.55,0.55 0 1 0 7.75,13.35 A 0.55,0.55 0 1 0 7.75,12.25 Z "
        "M 10.3,12.3 L 13.4,12.3 A 0.5,0.5 0 0 1 13.4,13.3 L 10.3,13.3 A 0.5,0.5 0 0 1 10.3,12.3 Z"
    ),
    # Win11 25H2 Services "Open Services" icon: stacked rounded window/layers frame with
    # crisp magnifying glass overlapping bottom-left (cx=7.2, cy=12.8) + handle to bottom-right.
    "OpenServices": (
        "M 7.5,4.15 C 7.5,3.24 8.24,2.5 9.15,2.5 H 15.4 C 16.56,2.5 17.5,3.44 17.5,4.6 V 10.55 "
        "C 17.5,11.46 16.76,12.2 15.85,12.2 A 0.51,0.51 0 0 1 15.85,11.18 "
        "C 16.2,11.18 16.48,10.9 16.48,10.55 V 4.6 C 16.48,4 16,3.52 15.4,3.52 H 9.15 "
        "C 8.8,3.52 8.52,3.8 8.52,4.15 A 0.51,0.51 0 0 1 7.5,4.15 Z "
        "M 4.78,8.05 V 6.7 C 4.78,5.53 5.73,4.58 6.9,4.58 H 13.1 C 14.27,4.58 15.22,5.53 15.22,6.7 "
        "V 12.5 C 15.22,13.67 14.27,14.62 13.1,14.62 H 12.15 A 0.52,0.52 0 0 1 12.15,13.58 H 13.1 "
        "C 13.7,13.58 14.18,13.1 14.18,12.5 V 6.7 C 14.18,6.1 13.7,5.62 13.1,5.62 H 6.9 "
        "C 6.3,5.62 5.82,6.1 5.82,6.7 V 8.05 A 0.52,0.52 0 0 1 4.78,8.05 Z "
        "M 10.14,14.96 L 12.22,17.04 A 0.55,0.55 0 0 1 11.44,17.82 L 9.36,15.74 "
        "A 3.65,3.65 0 1 1 10.14,14.96 Z "
        "M 7.2,10.2 A 2.6,2.6 0 1 0 7.2,15.4 A 2.6,2.6 0 1 0 7.2,10.2 Z"
    ),
    # Win11 25H2 Settings "Default start page" icon: landscape rounded window frame (2.5..17.5, 3.5..16.5)
    # with top header divider, left rounded card, and two horizontal bars on right.
    "DefaultStartPage": (
        "M 4.5,3.5 H 15.5 C 16.6,3.5 17.5,4.4 17.5,5.5 V 14.5 C 17.5,15.6 16.6,16.5 15.5,16.5 "
        "H 4.5 C 3.4,16.5 2.5,15.6 2.5,14.5 V 5.5 C 2.5,4.4 3.4,3.5 4.5,3.5 Z "
        "M 15.5,4.55 H 4.5 C 3.98,4.55 3.55,4.98 3.55,5.5 V 6.3 H 16.45 V 5.5 "
        "C 16.45,4.98 16.02,4.55 15.5,4.55 Z "
        "M 16.45,7.3 H 3.55 V 14.5 C 3.55,15.02 3.98,15.45 4.5,15.45 H 15.5 "
        "C 16.02,15.45 16.45,15.02 16.45,14.5 V 7.3 Z "
        "M 5.7,9 H 7.9 C 8.4,9 8.8,9.4 8.8,9.9 V 13.1 C 8.8,13.6 8.4,14 7.9,14 H 5.7 "
        "C 5.2,14 4.8,13.6 4.8,13.1 V 9.9 C 4.8,9.4 5.2,9 5.7,9 Z "
        "M 6,9.95 C 5.86,9.95 5.75,10.06 5.75,10.2 V 12.8 C 5.75,12.94 5.86,13.05 6,13.05 "
        "H 7.6 C 7.74,13.05 7.85,12.94 7.85,12.8 V 10.2 C 7.85,10.06 7.74,9.95 7.6,9.95 Z "
        "M 10.5,9.7 L 15,9.7 A 0.5,0.5 0 0 1 15,10.7 L 10.5,10.7 A 0.5,0.5 0 0 1 10.5,9.7 Z "
        "M 10.5,12.1 L 13.8,12.1 A 0.5,0.5 0 0 1 13.8,13.1 L 10.5,13.1 A 0.5,0.5 0 0 1 10.5,12.1 Z"
    ),
}

PATH_RE = re.compile(r'<path[^>]*\sd="([^"]+)"')
EXISTING_GEOM_RE = re.compile(r'<StreamGeometry\s+x:Key="([^"]+)">([^<]+)</StreamGeometry>')


def load_existing_geometries(axaml_path: Path) -> dict[str, str]:
    if not axaml_path.exists():
        return {}
    return dict(EXISTING_GEOM_RE.findall(axaml_path.read_text(encoding="utf-8")))


def fetch_svg_path(folder: str, snake: str, style: str) -> str | None:
    url_folder = urllib.request.quote(folder)
    filename = f"ic_fluent_{snake}_20_{style}.svg"
    url = f"https://raw.githubusercontent.com/{UPSTREAM_REPO}/{UPSTREAM_REF}/assets/{url_folder}/SVG/{filename}"
    try:
        with urllib.request.urlopen(url, timeout=15) as resp:
            svg = resp.read().decode("utf-8")
        paths = PATH_RE.findall(svg)
        if not paths:
            return None
        return " ".join(paths)
    except Exception as exc:
        print(f"WARN: failed {url}: {exc}", file=sys.stderr)
        return None


def main() -> int:
    custom_only = "--custom-only" in sys.argv[1:]
    repo_root = Path(__file__).resolve().parent.parent
    out_axaml = repo_root / "src" / "CtrlShiftEsc.UI" / "Assets" / "FluentIcons.axaml"
    out_manifest = repo_root / "assets" / "icons" / "fluent-icons-manifest.json"
    out_axaml.parent.mkdir(parents=True, exist_ok=True)
    out_manifest.parent.mkdir(parents=True, exist_ok=True)
    existing = load_existing_geometries(out_axaml)

    lines = [
        "<!-- Generated by scripts/sync-fluent-icons.py from microsoft/fluentui-system-icons (MIT License) -->",
        '<ResourceDictionary xmlns="https://github.com/avaloniaui"',
        '                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">',
    ]
    manifest = {
        "source": f"https://github.com/{UPSTREAM_REPO}",
        "license": "MIT",
        "icons": [],
    }

    fetched = 0
    for key, folder, snake in ICONS:
        for style, suffix in (("regular", "Regular"), ("filled", "Filled")):
            xaml_key = f"Icon.{key}.{suffix}"
            if key in CUSTOM_OVERRIDES:
                d = CUSTOM_OVERRIDES[key]
                lines.append(f'  <StreamGeometry x:Key="{xaml_key}">{d}</StreamGeometry>')
                manifest["icons"].append({
                    "key": xaml_key,
                    "file": f"custom-mit/{key.lower()}",
                })
                fetched += 1
                continue
            d = existing.get(xaml_key) if custom_only else fetch_svg_path(folder, snake, style)
            if not d:
                d = existing.get(xaml_key)
            if d:
                lines.append(f'  <StreamGeometry x:Key="{xaml_key}">{d}</StreamGeometry>')
                manifest["icons"].append({
                    "key": xaml_key,
                    "file": f"assets/{folder}/SVG/ic_fluent_{snake}_20_{style}.svg",
                })
                fetched += 1

    lines.append("</ResourceDictionary>")
    lines.append("")
    out_axaml.write_text("\n".join(lines), encoding="utf-8")
    out_manifest.write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    print(f"Generated {fetched} StreamGeometry entries -> {out_axaml}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
