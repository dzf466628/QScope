# -*- coding: utf-8 -*-
import io
f = r"C:\Users\Administrator\Desktop\QScope\agent\qscope_probe\runtime.py"
c = io.open(f, encoding="utf-8").read()

# __init__ 增加 icon_paths
old = '''    def __init__(self, app, source_records: dict, workdirs: list[str], pixmap_paths: dict | None = None):
        self.app = app
        self.records = source_records
        self.workdirs = workdirs
        self.pixmap_paths = pixmap_paths or {}'''
new = '''    def __init__(self, app, source_records: dict, workdirs: list[str], pixmap_paths: dict | None = None, icon_paths: dict | None = None):
        self.app = app
        self.records = source_records
        self.workdirs = workdirs
        self.pixmap_paths = pixmap_paths or {}
        self.icon_paths = icon_paths or {}'''
c = c.replace(old, new)

io.open(f, "w", encoding="utf-8", newline="").write(c)
print("OK")
