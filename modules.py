"""Модули «Задачи», «Система» и «Таймер»."""
import json, os, subprocess, sys, threading, time
import customtkinter as ctk
import lang
from lang import tr
try:
    import psutil
except ImportError:
    psutil = None

TASKS_FILE = os.path.join(os.path.dirname(os.path.abspath(__file__)), "widget_tasks.json")
METRICS = {"cpu": "Процессор", "gpu": "Видеокарта", "ram": "Память",
           "disk": "Диск C:", "battery": "Батарея"}


def setup(**ui):
    globals().update(ui)


def every(app, page, ms, fn):
    def run():
        if page.winfo_exists():
            fn()
            app.after(ms, run)
    run()


def button(parent, text, command, **kw):
    return ctk.CTkButton(parent, text=text, command=command, height=27, corner_radius=9, fg_color=LINE,
                         hover_color=HOVER, text_color=TEXT, **kw)


def draw_tasks(app, page):
    try:
        with open(TASKS_FILE, encoding="utf-8") as f:
            tasks = json.load(f)
    except (OSError, ValueError):
        tasks = []
    entry = ctk.CTkEntry(page, height=32, corner_radius=10, border_width=1,
                         border_color=LINE, fg_color=BG, text_color=TEXT,
                         placeholder_text_color=MUTED, placeholder_text=tr("Новая задача, затем Enter"))
    entry.pack(fill="x", padx=8, pady=(8, 2))
    entry.bind("<Button-1>", lambda e: entry.focus_force(), add="+")
    box = ctk.CTkScrollableFrame(page, fg_color="transparent", height=20)
    box.pack(fill="both", expand=True, padx=2, pady=(0, 6))

    def save():
        with open(TASKS_FILE, "w", encoding="utf-8") as f:
            json.dump(tasks, f, ensure_ascii=False)

    def show():
        if not box.winfo_exists():
            return
        for child in box.winfo_children():
            child.destroy()
        for task in tasks:
            row = ctk.CTkFrame(box, fg_color=BG, corner_radius=9)
            row.pack(fill="x", pady=1)
            done = ctk.BooleanVar(value=task["done"])

            def toggle(t=task, v=done):
                t["done"] = v.get()
                app.after_idle(show)
                save()

            def remove(t=task):
                tasks.remove(t)
                save()
                app.after(0, show)

            button(row, "✕", remove, width=26).pack(side="right")
            ctk.CTkCheckBox(row, text=task["text"], variable=done, command=toggle,
                            fg_color=ACCENT, checkmark_color=BG, hover_color=ACTIVE_HOVER,
                            checkbox_width=17, checkbox_height=17, width=1,
                            font=ctk.CTkFont(family="Segoe UI", size=12,
                                             overstrike=task["done"]),
                            text_color=MUTED if task["done"] else TEXT).pack(
                                side="left", padx=6, fill="x", expand=True)

    def add(_event):
        if entry.get().strip():
            tasks.append({"text": entry.get().strip(), "done": False})
            entry.delete(0, "end")
            save()
            show()

    entry.bind("<Return>", add)
    show()


gpu = {"value": None, "busy": False, "failed": False}


def read_gpu():
    """Загрузка 3D-движка GPU через счётчики Windows (любой производитель)."""
    query = ("(Get-CimInstance Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine "
             "| Where-Object Name -like '*engtype_3D*' "
             "| Measure-Object UtilizationPercentage -Sum).Sum")
    try:
        out = subprocess.run(["powershell", "-NoProfile", "-Command", query],
                             capture_output=True, text=True, timeout=10,
                             creationflags=0x08000000).stdout.strip()
        gpu.update(value=min(100.0, float(out.replace(",", "."))), failed=False)
    except (OSError, ValueError, subprocess.SubprocessError):
        gpu.update(value=None, failed=True)
    gpu["busy"] = False


def read_metric(key):
    if key == "gpu":
        if not gpu["busy"]:
            gpu["busy"] = True
            threading.Thread(target=read_gpu, daemon=True).start()
        return gpu["value"]
    if not psutil:
        return None
    if key == "cpu":
        return psutil.cpu_percent()
    if key == "ram":
        return psutil.virtual_memory().percent
    if key == "disk":
        return psutil.disk_usage("C:\\" if sys.platform == "win32" else "/").percent
    battery = psutil.sensors_battery()
    return battery.percent if battery else None


def draw_system(app, page):
    page.grid_columnconfigure(1, weight=1)
    rows = []
    for i, key in enumerate(app.config_data.get("metrics", list(METRICS))):
        page.grid_rowconfigure(i, weight=1)
        label(page, METRICS[key], 12, TEXT, True).grid(
            row=i, column=0, sticky="w", padx=(10, 6))
        bar = ctk.CTkProgressBar(page, progress_color=ACCENT, fg_color=BG,
                                 height=7, width=32)
        bar.grid(row=i, column=1, sticky="ew")
        text = label(page, "", 11, ACCENT, True, width=62, fg_color=BG, corner_radius=6)
        text.grid(row=i, column=2, padx=8)
        rows.append((key, text, bar))

    def update():
        for key, text, bar in rows:
            value = read_metric(key)
            shown = tr("нет данных") if value is None else f"{value:.0f}%"
            text.configure(text=shown, text_color=MUTED if value is None else ACCENT)
            bar.set((value or 0) / 100)

    every(app, page, 2000, update)


class Clock:
    def __init__(self):
        self.total, self.since = 0, None

    def elapsed(self):
        return self.total + (time.monotonic() - self.since if self.since else 0)

    def toggle(self):
        if self.since:
            self.total, self.since = self.elapsed(), None
        else:
            self.since = time.monotonic()


down, watch = Clock(), Clock()
mode = ["Обратный отсчёт"]


def draw_timer(app, page):
    def duration():
        return app.config_data.get("timer_seconds", app.config_data.get("minutes", 5) * 60)

    def commit(event=None):
        if not fields:
            return True
        h, m, sec = (int(field.get() or "0") for field in fields)
        total = h * 3600 + m * 60 + sec
        if not total:
            for field in fields:
                field.configure(border_color=ERROR)
            return False
        for field, value in zip(fields, (h, m, sec)):
            field.configure(border_color=LINE)
            if field.get() != f"{value:02d}":
                field.delete(0, "end")
                field.insert(0, f"{value:02d}")
        if total != duration():
            down.__init__()
            app.config_data["timer_seconds"] = total
            app.config_data["minutes"] = max(1, total // 60)
            app._save_config()
        return True

    def alarm():
        if down.since and down.elapsed() >= duration():
            down.__init__()
            app.bell()
            app._show()
            if app.tray:
                app.tray.notify(tr("Время вышло"), tr("Таймер"))
        elif down.since:
            app.after(200, alarm)

    def start():
        clock = down if mode[0] == "Обратный отсчёт" else watch
        if clock is down and not commit():
            return
        clock.toggle()
        if clock is down and down.since:
            alarm()

    names = {tr(n): n for n in ("Обратный отсчёт", "Секундомер")}

    def select(title):
        mode[0] = names[title]
        app.after(0, app._redraw)

    switch = ctk.CTkSegmentedButton(page, values=list(names), command=select,
                                    fg_color=LINE, unselected_color=LINE,
                                    selected_color=TINT, selected_hover_color=HOVER,
                                    unselected_hover_color=HOVER, text_color=TEXT,
                                    font=("Segoe UI", 12), corner_radius=10)
    switch.set(tr(mode[0]))
    switch.pack(pady=(8, 0))
    face = label(page, "", 32, ACCENT, True)
    face.pack(expand=True)
    fields = []
    if mode[0] == "Обратный отсчёт":
        adjust = ctk.CTkFrame(page, fg_color="transparent")
        adjust.pack()

        def step(index, delta):
            field = fields[index]
            limit = 99 if index == 0 else 59
            value = max(0, min(limit, int(field.get() or "0") + delta))
            field.delete(0, "end")
            field.insert(0, str(value))
            commit()
            return "break"

        def finish(event):
            if commit():
                app.focus_set()
            return "break"

        def leave():
            if page.winfo_exists() and app.focus_get() not in [f._entry for f in fields]:
                commit()

        hours, remainder = divmod(duration(), 3600)
        units = ("h", "m", "s") if lang.current == "en" else ("ч", "мин", "с")
        for i, value in enumerate((hours, remainder // 60, remainder % 60)):
            limit = 99 if i == 0 else 59

            def valid(text, maximum=limit):
                return not text or (len(text) <= 2 and text.isascii()
                                    and text.isdigit() and int(text) <= maximum)

            field = ctk.CTkEntry(adjust, width=42, height=26, justify="center",
                                 font=("Segoe UI", 14, "bold"), fg_color=BG,
                                 border_color=LINE, text_color=TEXT, validate="key",
                                 validatecommand=(adjust.register(valid), "%P"))
            fields.append(field)
            field.insert(0, f"{value:02d}")
            field.pack(side="left", padx=(4, 2))
            label(adjust, units[i], 11, MUTED).pack(side="left", padx=(0, 4))
            field.bind("<Button-1>", lambda e: e.widget.focus_force(), add="+")
            field.bind("<FocusIn>", lambda e: e.widget.selection_range(0, "end"))
            field.bind("<ButtonRelease-1>", lambda e: e.widget.selection_range(0, "end"))
            field.bind("<Up>", lambda e, j=i: step(j, 1))
            field.bind("<Down>", lambda e, j=i: step(j, -1))
            field.bind("<Return>", finish)
            field.bind("<FocusOut>", lambda e: app.after_idle(leave))

    row = ctk.CTkFrame(page, fg_color="transparent")
    row.pack(pady=8)
    go = ctk.CTkButton(row, text="", command=start, width=126, height=28,
                       corner_radius=10, fg_color=ACCENT, text_color=BG,
                       hover_color=ACTIVE_HOVER, font=("Segoe UI", 13, "bold"))
    go.pack(side="left", padx=3)
    button(row, tr("Сброс"), lambda: (down if mode[0] == "Обратный отсчёт" else watch).__init__(),
           width=90).pack(side="left", padx=3)

    def update():
        clock = down if mode[0] == "Обратный отсчёт" else watch
        value = (max(0, duration() - down.elapsed() + 0.99)
                 if clock is down else watch.elapsed())
        m, s = divmod(int(value), 60)
        if clock is down:
            face.configure(text=f"{m // 60:02d}:{m % 60:02d}:{s:02d}")
        else:
            face.configure(text=f"{m:02d}:{s:02d}")
        go.configure(text=tr("Пауза" if clock.since else "Старт"))

    every(app, page, 200, update)


DRAW = {"tasks": draw_tasks, "system": draw_system, "timer": draw_timer}
