import ctypes
from ctypes import wintypes
import json
import os
import queue
import socket
import sys
import threading
import time
import tkinter as tk
import xml.etree.ElementTree as ET
from datetime import date, timedelta

import customtkinter as ctk
import requests
from requests.adapters import HTTPAdapter
from urllib3.util.retry import Retry

try:  # без этих библиотек виджет работает, но без значка в трее
    import pystray
    from PIL import Image, ImageDraw
except ImportError:
    pystray = None

BASE_DIR = os.path.dirname(os.path.abspath(__file__))
CONFIG_FILE = os.path.join(BASE_DIR, "widget_config.json")
CACHE_FILE = os.path.join(BASE_DIR, "widget_cache.json")
NOTES_FILE = os.path.join(BASE_DIR, "widget_notes.json")
REFRESH_MS = 10 * 60 * 1000
IS_WINDOWS = sys.platform == "win32"
GAP = 0   # отступ от краёв экрана и панели задач

# цвета: (светлая тема, тёмная тема)
BG, CARD = ("#eef1f5", "#14181f"), ("#ffffff", "#1e2530")
LINE, TEXT = ("#dfe5ec", "#2c3543"), ("#17202b", "#eef2f7")
MUTED, ACCENT = ("#5d6879", "#8b97a8"), ("#1667c1", "#6cb6ff")
UP, DOWN = ("#13803f", "#5fd38d"), ("#c5352b", "#ff7b72")
ERROR = ("#a35d00", "#ffb454")


def pick(color):
    """Один цвет под текущую тему: для Canvas, который не понимает пары."""
    return color[ctk.get_appearance_mode() == "Dark"]


FONT = "Segoe UI"

MIN_W, MIN_H, MAX_W, MAX_H = 280, 260, 450, 460
TABS = {"currency": "Валюты", "weather": "Погода", "notes": "Заметки"}
CURRENCIES = ("USD", "EUR", "CNY", "GBP", "KZT")
WEEKDAYS = ("Пн", "Вт", "Ср", "Чт", "Пт", "Сб", "Вс")


# ---------- Данные (без обращений к интерфейсу) ----------

def make_session():
    session = requests.Session()
    retry = Retry(total=2, backoff_factor=0.6,
                  status_forcelist=(429, 500, 502, 503, 504))
    session.mount("https://", HTTPAdapter(max_retries=retry))
    session.headers["User-Agent"] = "MyDesktopWidget/2.0"
    return session


def get_json(url, **params):
    with make_session() as session:
        response = session.get(url, params=params, timeout=(4, 8))
        response.raise_for_status()
        return response.json()


def find_city(name):
    data = get_json("https://geocoding-api.open-meteo.com/v1/search",
                    name=name, count=1, language="ru")
    if not data.get("results"):
        return None
    place = data["results"][0]
    return {"city": place["name"], "lat": place["latitude"],
            "lon": place["longitude"]}


def fetch_currency(_config):
    data = get_json("https://www.cbr-xml-daily.ru/daily_json.js")
    rows = []
    for code in CURRENCIES:
        item = data["Valute"][code]
        rows.append({"code": code, "id": item["ID"], "nominal": item["Nominal"],
                     "value": item["Value"],
                     "diff": item["Value"] - item["Previous"]})
    return {"rows": rows, "date": data["Date"][:10]}


def fetch_history(currency_id):
    """Курсы ЦБ за последние 30 дней: [(дата, значение), ...]."""
    end = date.today() + timedelta(days=1)
    start = end - timedelta(days=31)
    with make_session() as session:
        response = session.get(
            "https://www.cbr.ru/scripts/XML_dynamic.asp", timeout=(4, 8),
            params={"date_req1": start.strftime("%d/%m/%Y"),
                    "date_req2": end.strftime("%d/%m/%Y"),
                    "VAL_NM_RQ": currency_id})
        response.raise_for_status()
    points = [(r.get("Date"), float(r.findtext("Value").replace(",", ".")))
              for r in ET.fromstring(response.content).findall("Record")]
    if len(points) < 2:
        raise ValueError("мало данных для графика")
    return points


def fetch_weather(config):
    data = get_json(
        "https://api.open-meteo.com/v1/forecast",
        latitude=config["lat"], longitude=config["lon"],
        current="temperature_2m,apparent_temperature,relative_humidity_2m,"
                "surface_pressure,wind_speed_10m,weather_code",
        daily="weather_code,temperature_2m_max,temperature_2m_min",
        timezone="auto", forecast_days=4, wind_speed_unit="ms")
    now, daily = data["current"], data["daily"]
    days = list(zip(daily["time"], daily["weather_code"],
                    daily["temperature_2m_max"], daily["temperature_2m_min"]))
    return {"city": config["city"], "now": now, "days": days[1:]}


def describe(code):
    """Код погоды WMO -> (значок, описание)."""
    groups = (
        ((0,), "☀", "Ясно"),
        ((1, 2), "⛅", "Переменная облачность"),
        ((3,), "☁", "Пасмурно"),
        ((45, 48), "🌫", "Туман"),
        ((51, 53, 55, 56, 57), "🌦", "Морось"),
        ((61, 63, 65, 66, 67, 80, 81, 82), "🌧", "Дождь"),
        ((71, 73, 75, 77, 85, 86), "❄", "Снег"),
        ((95, 96, 99), "⛈", "Гроза"),
    )
    for codes, icon, text in groups:
        if code in codes:
            return icon, text
    return "•", "Нет описания"


def read_json(path):
    try:
        with open(path, "r", encoding="utf-8") as f:
            data = json.load(f)
        return data if isinstance(data, dict) else {}
    except (OSError, ValueError):
        return {}


def write_json(path, data):
    """Атомарная запись: сбой не испортит старый файл."""
    tmp = path + ".tmp"
    try:
        with open(tmp, "w", encoding="utf-8") as f:
            json.dump(data, f, ensure_ascii=False, indent=2)
        os.replace(tmp, path)
    except OSError as e:
        print(f"Не удалось сохранить {path}: {e}", file=sys.stderr)


def label(parent, text, size=12, color=TEXT, bold=False, **kw):
    return ctk.CTkLabel(parent, text=text, text_color=color, height=size + 8,
                        font=(FONT, size, "bold" if bold else "normal"), **kw)


# ---------- Интерфейс ----------

PORT = 47653


def claim_instance():
    """Возвращает сокет, а если виджет уже запущен, просит его показаться."""
    server = socket.socket()
    try:
        server.bind(("127.0.0.1", PORT))
        server.listen()
        return server
    except OSError:
        server.close()
        try:
            socket.create_connection(("127.0.0.1", PORT), timeout=2).close()
        except OSError:
            pass
        return None


class DesktopWidget(ctk.CTk):

    def __init__(self):
        super().__init__(fg_color=BG)
        self.config_data = read_json(CONFIG_FILE)
        ctk.set_appearance_mode(self.config_data.get("theme", "dark"))
        self.data = read_json(CACHE_FILE)
        self.errors = {}
        self.results = queue.Queue()
        self.busy = set()
        self.tab = "currency"
        self.page = None
        self.animation = None
        self.in_settings = False
        self.chart = None
        self.history = {}
        self.tray = None
        if self.config_data.get("layout") != 3:  # разовый переход на низкий вид
            self.config_data.update(width=300, height=270, layout=3)
        self.win_w = self._clamp(self.config_data.get("width", 300), MIN_W, MAX_W)
        self.win_h = self._clamp(self.config_data.get("height", 270), MIN_H, MAX_H)

        self.title("Виджет")
        self.overrideredirect(True)
        self.attributes("-alpha", 0.96)
        self.attributes("-topmost", self.config_data.get("topmost", False))
        self.pos = (self.config_data.get("x", 100),
                    self.config_data.get("y", 100))
        self._place()

        self._build_top_bar()
        self.body = ctk.CTkFrame(self, fg_color="transparent")
        self.body.pack(fill="both", expand=True, padx=10, pady=(0, 8))

        self.bind("<Left>", lambda e: self._arrow(e, -1))
        self.bind("<Right>", lambda e: self._arrow(e, 1))
        self.bind("<F5>", lambda e: self.refresh())

        if IS_WINDOWS:
            self.after(50, self._setup_window)

        if {"city", "lat", "lon"} <= self.config_data.keys():
            self.show_main()
        else:
            self.show_settings()

        self.after(100, self._poll_results)
        self._auto_refresh()
        if pystray:
            self._start_tray()

    # --- окно ---

    @staticmethod
    def _clamp(value, low, high):
        return max(low, min(int(value), high))

    def _setup_window(self):
        user32 = ctypes.windll.user32
        hwnd = user32.GetParent(self.winfo_id()) or self.winfo_id()
        style = user32.GetWindowLongW(hwnd, -20)
        style = (style & ~0x00040000) | 0x00000080  # убрать из панели задач
        user32.SetWindowLongW(hwnd, -20, style)
        try:  # скруглённые углы в Windows 11
            ctypes.windll.dwmapi.DwmSetWindowAttribute(
                hwnd, 33, ctypes.byref(ctypes.c_int(2)), 4)
        except (AttributeError, OSError):
            pass
        self.withdraw()
        self.after(10, self.deiconify)
        self.after(300, self._place)
        self.after(300, self._pin_to_desktop)

    def _pin_to_desktop(self):
        """Делает рабочий стол владельцем окна: Win+D его не прячет."""
        user32 = ctypes.windll.user32
        user32.FindWindowW.restype = wintypes.HWND
        progman = user32.FindWindowW("Progman", None)
        hwnd = user32.GetParent(self.winfo_id()) or self.winfo_id()
        set_long = getattr(user32, "SetWindowLongPtrW", user32.SetWindowLongW)
        set_long.argtypes = [wintypes.HWND, ctypes.c_int, ctypes.c_void_p]
        set_long(hwnd, -8, progman)  # -8 = GWLP_HWNDPARENT

    def _work_area(self, x, y):
        """Свободная область ближайшего монитора, без панели задач."""
        if not IS_WINDOWS:
            return 0, 0, self.winfo_screenwidth(), self.winfo_screenheight()

        class MonitorInfo(ctypes.Structure):
            _fields_ = [("cbSize", wintypes.DWORD), ("rcMonitor", wintypes.RECT),
                        ("rcWork", wintypes.RECT), ("dwFlags", wintypes.DWORD)]

        user32 = ctypes.windll.user32
        user32.MonitorFromPoint.argtypes = [wintypes.POINT, wintypes.DWORD]
        user32.MonitorFromPoint.restype = wintypes.HANDLE
        user32.GetMonitorInfoW.argtypes = [wintypes.HANDLE,
                                           ctypes.POINTER(MonitorInfo)]
        info = MonitorInfo(cbSize=ctypes.sizeof(MonitorInfo))
        monitor = user32.MonitorFromPoint(wintypes.POINT(x, y), 2)
        user32.GetMonitorInfoW(monitor, ctypes.byref(info))
        work = info.rcWork
        return work.left, work.top, work.right, work.bottom

    def _fit(self, x, y, height):
        """Позиция окна с отступом GAP, с учётом масштаба Windows."""
        scale = self._get_window_scaling()
        width, height = round(self.win_w * scale), round(height * scale)
        gap = round(GAP * scale)
        left, top, right, bottom = self._work_area(x + width // 2,
                                                   y + height // 2)
        return (self._clamp(x, left + gap, right - width - gap),
                self._clamp(y, top + gap, bottom - height - gap))

    def _place(self):
        height = max(self.win_h, 390) if getattr(self, "in_settings", False) \
            else self.win_h
        x, y = self._fit(*self.pos, height)
        self.geometry(f"{self.win_w}x{height}+{x}+{y}")

    def _save_config(self):
        self.config_data.update(width=self.win_w, height=self.win_h,
                                x=self.pos[0], y=self.pos[1])
        write_json(CONFIG_FILE, self.config_data)

    def _start_drag(self, event):
        self._drag = (event.x_root - self.winfo_x(),
                      event.y_root - self.winfo_y())

    def _on_drag(self, event):
        self.pos = self._fit(event.x_root - self._drag[0],
                             event.y_root - self._drag[1], self.win_h)
        self.geometry("+{}+{}".format(*self.pos))

    def _close(self):
        if self.in_settings:
            self._restore_size()
        self._save_config()
        if self.tray:
            self.tray.stop()
        self.destroy()

    def _hide(self):
        if self.tray:
            self.withdraw()
        else:
            self._close()

    def _start_tray(self):
        image = Image.new("RGBA", (64, 64))
        draw = ImageDraw.Draw(image)
        draw.rounded_rectangle((0, 0, 63, 63), 14, fill=CARD[1])
        draw.line((10, 46, 24, 30, 36, 38, 54, 16), fill=ACCENT[1], width=7)

        def send(command):
            return lambda *_: self.results.put((command, None, None))

        menu = pystray.Menu(
            pystray.MenuItem("Показать / скрыть", send("toggle"), default=True),
            pystray.MenuItem("Обновить", send("refresh")),
            pystray.MenuItem("Выход", send("quit")))
        self.tray = pystray.Icon("widget", image, "Виджет", menu)
        threading.Thread(target=self.tray.run, daemon=True).start()

    def _icon_button(self, parent, text, command, hover=LINE):
        button = ctk.CTkButton(parent, text=text, command=command, width=28,
                               height=26, fg_color="transparent",
                               hover_color=hover, text_color=MUTED,
                               font=(FONT, 14))
        button.pack(side="right", padx=1)
        return button

    def _build_top_bar(self):
        bar = ctk.CTkFrame(self, fg_color="transparent", height=36)
        bar.pack(fill="x", padx=6, pady=2)
        title = label(bar, "Виджет", 13, bold=True)
        title.pack(side="left", padx=6)
        self._icon_button(bar, "✕", self._hide, hover="#c42b1c")
        self._icon_button(bar, "⚙", self.show_settings)
        self._icon_button(bar, "↻", self.refresh)
        for widget in (bar, title):
            widget.bind("<ButtonPress-1>", self._start_drag)
            widget.bind("<B1-Motion>", self._on_drag)
            widget.bind("<ButtonRelease-1>", lambda e: self._save_config())

    def _clear_body(self):
        if self.animation:
            self.after_cancel(self.animation)
            self.animation = None
        for child in self.body.winfo_children():
            child.destroy()
        self.page = None

    # --- главный экран ---

    def show_main(self):
        self.in_settings = False
        self._clear_body()
        self._place()

        self.tabs = ctk.CTkSegmentedButton(
            self.body, values=list(TABS.values()), command=self._select_title,
            fg_color=CARD, unselected_color=CARD, selected_color=LINE,
            selected_hover_color=LINE, text_color=TEXT, font=(FONT, 12, "bold"))
        self.tabs.set(TABS[self.tab])
        self.tabs.pack(fill="x", pady=(0, 4))

        self.status = label(self.body, "", 10, MUTED)
        self.status.pack(side="bottom", fill="x")

        self.viewport = ctk.CTkFrame(self.body, fg_color=CARD, corner_radius=12)
        self.viewport.pack(fill="both", expand=True)
        self.page = self._make_page()
        self.page.place(relx=0, rely=0.02, relwidth=1, relheight=0.96)
        self._update_status()

    def _select_title(self, title):
        key = next(k for k, v in TABS.items() if v == title)
        if key != self.tab:
            keys = list(TABS)
            self._switch(key, 1 if keys.index(key) > keys.index(self.tab) else -1)

    def _arrow(self, event, direction):
        if self.in_settings or event.widget.winfo_class() in ("Entry", "Text"):
            return
        keys = list(TABS)
        key = keys[(keys.index(self.tab) + direction) % len(keys)]
        self._switch(key, direction)

    def _switch(self, key, direction):
        if self.animation:
            self.tabs.set(TABS[self.tab])
            return
        self.tab, self.chart = key, None
        self.focus_set()
        self.tabs.set(TABS[key])
        old, new = self.page, self._make_page()
        self._update_status()

        def animate(step=1, steps=12):
            progress = 1 - (1 - step / steps) ** 3
            old.place(relx=-direction * progress)
            new.place(relx=direction * (1 - progress), rely=0.02,
                      relwidth=1, relheight=0.96)
            if step < steps:
                self.animation = self.after(14, animate, step + 1)
            else:
                old.destroy()
                self.page, self.animation = new, None

        animate()

    def _make_page(self):
        page = ctk.CTkFrame(self.viewport, fg_color=CARD, corner_radius=12)
        data = self.data.get(self.tab)
        if self.tab == "notes":
            self._draw_notes(page)
        elif self.tab == "currency" and self.chart:
            self._draw_chart(page, self.chart)
        elif not data:
            text = self.errors.get(self.tab, "Загрузка…")
            label(page, text, 12, MUTED, wraplength=220).pack(expand=True)
        elif self.tab == "currency":
            self._draw_currency(page, data)
        else:
            self._draw_weather(page, data)
        return page

    def _draw_currency(self, page, data):
        page.grid_columnconfigure(1, weight=1)
        for row, item in enumerate(data["rows"]):
            page.grid_rowconfigure(row, weight=1)
            name = item["code"]
            if item["nominal"] > 1:
                name = f"{item['nominal']} {name}"
            label(page, name, 13, MUTED, True).grid(
                row=row, column=0, sticky="w", padx=(14, 4))
            label(page, f"{item['value']:.2f} ₽", 17, TEXT, True).grid(
                row=row, column=1, sticky="e")
            diff = round(item["diff"], 2)
            arrow, color = (("▲", UP) if diff > 0 else
                            ("▼", DOWN) if diff < 0 else ("•", MUTED))
            label(page, f"{arrow} {abs(diff):.2f}", 11, color, width=64,
                  anchor="e").grid(row=row, column=2, padx=(4, 12))
            for cell in page.grid_slaves(row=row):
                cell.configure(cursor="hand2")
                cell.bind("<Button-1>",
                          lambda e, code=item["code"]: self._open_chart(code))

    def _open_chart(self, code):
        self.chart = code
        self._load_history(code)
        self.after(0, self._redraw)

    def _close_chart(self):
        self.chart = None
        self.after(0, self._redraw)

    def _load_history(self, code):
        rows = self.data.get("currency", {}).get("rows", [])
        item = next((r for r in rows if r["code"] == code), {})
        cached = self.history.get(code)
        fresh = cached and time.time() - cached[0] < 3600
        if item.get("id") and not fresh:
            self.errors.pop("history:" + code, None)
            self._run("history:" + code, lambda: fetch_history(item["id"]))

    def _draw_chart(self, page, code):
        head = ctk.CTkFrame(page, fg_color="transparent")
        head.pack(fill="x", padx=6, pady=(4, 0))
        ctk.CTkButton(head, text="‹ Назад", width=60, height=22, fg_color=LINE,
                      text_color=TEXT, hover_color=CARD,
                      command=self._close_chart).pack(side="left")
        label(head, f"{code}, 30 дней", 12, bold=True).pack(side="right", padx=4)
        cached = self.history.get(code)
        if not cached:
            text = self.errors.get("history:" + code, "Загрузка…")
            label(page, text, 12, MUTED, wraplength=220).pack(expand=True)
            return
        points = cached[1]
        canvas = tk.Canvas(page, bg=pick(CARD), highlightthickness=0, height=1)
        canvas.pack(fill="both", expand=True, padx=8, pady=(2, 6))

        def draw(event):
            canvas.delete("all")
            scale = self._get_window_scaling()
            w, h, pad = event.width, event.height, 4 * scale
            top, bottom = 18 * scale, 32 * scale
            values = [v for _, v in points]
            low, high = min(values), max(values)
            coords = []
            for i, value in enumerate(values):
                coords.append(pad + i * (w - 2 * pad) / (len(values) - 1))
                coords.append(top + (high - value) / ((high - low) or 1)
                              * (h - top - bottom))
            canvas.create_line(*coords, fill=pick(ACCENT), width=2 * scale)
            font = (FONT, -int(11 * scale))

            def text(x, y, value, anchor, color=MUTED):
                canvas.create_text(x, y, text=value, anchor=anchor,
                                   fill=pick(color), font=font)

            text(pad, 0, f"макс. {high:.2f} ₽", "nw")
            text(w - pad, 0, f"сейчас {values[-1]:.2f} ₽", "ne", TEXT)
            text(pad, h - 15 * scale, f"мин. {low:.2f} ₽", "sw")
            text(pad, h, points[0][0][:5], "sw")
            text(w - pad, h, points[-1][0][:5], "se")

        canvas.bind("<Configure>", draw)

    def _draw_notes(self, page):
        box = ctk.CTkTextbox(page, fg_color=CARD, text_color=TEXT,
                             font=(FONT, 13), wrap="word", height=1)
        box.pack(fill="both", expand=True, padx=6, pady=6)
        box.insert("1.0", read_json(NOTES_FILE).get("text", ""))
        inner = box._textbox
        inner.edit_modified(False)

        def save(_event):
            if inner.edit_modified():
                write_json(NOTES_FILE, {"text": box.get("1.0", "end-1c")})
                inner.edit_modified(False)

        inner.bind("<<Modified>>", save)
        inner.bind("<Button-1>", lambda e: inner.focus_force(), add="+")

    def _draw_weather(self, page, data):
        now = data["now"]
        icon, text = describe(now["weather_code"])
        label(page, data["city"], 11, MUTED).pack()
        label(page, f"{icon}  {round(now['temperature_2m']):+d}°", 28,
              TEXT, True).pack()
        label(page, f"{text}, ощущается как "
              f"{round(now['apparent_temperature']):+d}°", 11).pack()
        pressure = now["surface_pressure"] * 0.750062
        label(page, f"{now['wind_speed_10m']:.0f} м/с   "
              f"{now['relative_humidity_2m']}%   "
              f"{pressure:.0f} мм рт. ст.", 11, MUTED).pack()

        forecast = ctk.CTkFrame(page, fg_color="transparent")
        forecast.pack(side="bottom", fill="x", padx=6, pady=(0, 3))
        for column, (date, code, high, low) in enumerate(data["days"]):
            forecast.grid_columnconfigure(column, weight=1, uniform="day")
            weekday = WEEKDAYS[time.strptime(date, "%Y-%m-%d").tm_wday]
            cell = ctk.CTkFrame(forecast, fg_color=LINE, corner_radius=8)
            cell.grid(row=0, column=column, sticky="ew", padx=2)
            label(cell, f"{weekday} {describe(code)[0]}", 11, MUTED).pack(
                pady=(3, 0))
            label(cell, f"{round(high):+d}° / {round(low):+d}°", 11).pack(
                pady=(0, 3))

    def _update_status(self):
        if self.in_settings or not hasattr(self, "status"):
            return
        data = self.data.get(self.tab)
        stamp = ""
        if data:
            stamp = time.strftime("%d.%m %H:%M",
                                  time.localtime(data["fetched"]))
        if self.tab in self.busy:
            text, color = "Обновление…", MUTED
        elif self.tab in self.errors:
            text, color = self.errors[self.tab], ERROR
            if stamp:
                text = f"Нет обновления. Данные от {stamp}"
        elif data:
            text, color = f"Обновлено {stamp}", MUTED
            if self.tab == "currency":
                day = ".".join(reversed(data["date"].split("-")))
                text = f"Курс ЦБ на {day}, получен {stamp[-5:]}"
        else:
            text, color = "", MUTED
        self.status.configure(text=text, text_color=color)

    def _redraw(self):
        if self.in_settings or self.animation:
            return
        old, self.page = self.page, self._make_page()
        self.page.place(relx=0, rely=0.02, relwidth=1, relheight=0.96)
        old.destroy()
        self._update_status()

    # --- настройки ---

    def show_settings(self):
        if self.in_settings:
            return
        self.in_settings = True
        self._clear_body()
        self.saved_size = (self.win_w, self.win_h)
        self._place()

        frame = ctk.CTkFrame(self.body, fg_color=CARD, corner_radius=12)
        frame.pack(fill="both", expand=True)
        label(frame, "Настройки", 15, bold=True).pack(pady=(10, 6))
        self.city_entry = ctk.CTkEntry(
            frame, placeholder_text="Город, например Москва", width=220)
        self.city_entry.pack()
        self.city_entry.insert(0, self.config_data.get("city", ""))
        self.city_entry.bind("<Return>", lambda e: self._save_settings())

        for title, attr, low, high in (("Ширина", "win_w", MIN_W, MAX_W),
                                       ("Высота", "win_h", MIN_H, MAX_H)):
            caption = label(frame, f"{title}: {getattr(self, attr)}", 11, MUTED)
            caption.pack(pady=(6, 0))

            def resize(value, title=title, attr=attr, caption=caption):
                setattr(self, attr, int(value))
                caption.configure(text=f"{title}: {int(value)}")
                self._place()

            slider = ctk.CTkSlider(frame, from_=low, to=high, width=220,
                                   command=resize)
            slider.set(getattr(self, attr))
            slider.pack()

        self.topmost = ctk.BooleanVar(
            value=self.config_data.get("topmost", False))
        ctk.CTkSwitch(frame, text="Поверх всех окон", variable=self.topmost,
                      font=(FONT, 12), text_color=TEXT).pack(pady=(8, 4))
        self.light = ctk.BooleanVar(
            value=self.config_data.get("theme") == "light")
        ctk.CTkSwitch(frame, text="Светлая тема", variable=self.light,
                      font=(FONT, 12), text_color=TEXT).pack(pady=(0, 4))
        self.settings_status = label(frame, "", 11, ERROR)
        self.settings_status.pack()

        buttons = ctk.CTkFrame(frame, fg_color="transparent")
        buttons.pack(pady=4)
        self.save_button = ctk.CTkButton(
            buttons, text="Сохранить", width=100, command=self._save_settings)
        self.save_button.pack(side="left", padx=4)
        if "city" in self.config_data:
            ctk.CTkButton(buttons, text="Назад", width=80, fg_color=LINE,
                          text_color=TEXT, hover_color=BG,
                          command=self._cancel_settings).pack(side="left", padx=4)

    def _restore_size(self):
        self.win_w, self.win_h = self.saved_size

    def _cancel_settings(self):
        self._restore_size()
        self.show_main()

    def _save_settings(self):
        name = self.city_entry.get().strip()
        if not name:
            self.settings_status.configure(text="Введите название города")
        elif name == self.config_data.get("city") and "lat" in self.config_data:
            self._apply_settings({})
        else:
            self.save_button.configure(state="disabled", text="Поиск…")
            self._run("city", lambda: find_city(name))

    def _apply_settings(self, place):
        if place and place["city"] != self.config_data.get("city"):
            self.data.pop("weather", None)
        self.config_data.update(place, topmost=self.topmost.get(),
                                theme="light" if self.light.get() else "dark")
        ctk.set_appearance_mode(self.config_data["theme"])
        if IS_WINDOWS:
            self.after(300, self._pin_to_desktop)
        self.attributes("-topmost", self.topmost.get())
        self.show_main()
        self._save_config()
        self.refresh()

    # --- повторный запуск ---

    def listen(self, server):
        def worker():
            while True:
                server.accept()[0].close()
                self.results.put(("show", None, None))

        threading.Thread(target=worker, daemon=True).start()

    def _show(self):
        self.deiconify()
        if IS_WINDOWS:
            user32 = ctypes.windll.user32
            hwnd = user32.GetParent(self.winfo_id()) or self.winfo_id()
            user32.ShowWindow(hwnd, 9)
            self._pin_to_desktop()
        self._place()
        self.attributes("-topmost", True)
        self.lift()
        self.after(300, lambda: self.attributes(
            "-topmost", self.config_data.get("topmost", False)))

    # --- фоновые задачи ---

    def _run(self, key, job):
        """Запускает job в потоке, результат возвращает через очередь."""
        if key in self.busy:
            return
        self.busy.add(key)

        def worker():
            try:
                self.results.put((key, job(), None))
            except Exception as e:
                print(f"{key}: {e!r}", file=sys.stderr)
                self.results.put((key, None, e))

        threading.Thread(target=worker, daemon=True).start()

    def refresh(self):
        config = dict(self.config_data)
        self._run("currency", lambda: fetch_currency(config))
        if "lat" in config:
            self._run("weather", lambda: fetch_weather(config))
        self._update_status()

    def _auto_refresh(self):
        self.refresh()
        self.after(REFRESH_MS, self._auto_refresh)

    def _poll_results(self):
        while not self.results.empty():
            key, value, error = self.results.get()
            self.busy.discard(key)
            if key == "quit":
                self._close()
                return
            if key == "toggle":
                if self.state() == "withdrawn":
                    self._show()
                else:
                    self.withdraw()
                continue
            if key == "refresh":
                self.refresh()
                continue
            if key.startswith("history:"):
                code = key.split(":")[1]
                if error:
                    self.errors[key] = "Не удалось загрузить историю курса"
                else:
                    self.history[code] = (time.time(), value)
                if self.tab == "currency" and self.chart == code:
                    self._redraw()
                continue
            if key == "show":
                self._show()
                continue
            if key == "city":
                self._on_city(value, error)
                continue
            # город сменили, пока грузилась погода для старого
            if (key == "weather" and value
                    and value["city"] != self.config_data.get("city")):
                self.refresh()
                continue
            if error:
                offline = isinstance(error, requests.ConnectionError)
                self.errors[key] = ("Нет подключения к интернету" if offline
                                    else "Сервис не отвечает. Нажмите ↻")
            else:
                self.errors.pop(key, None)
                value["fetched"] = time.time()
                self.data[key] = value
                write_json(CACHE_FILE, self.data)
            if key == self.tab:
                self._redraw()
        self.after(100, self._poll_results)

    def _on_city(self, place, error):
        if not self.in_settings:
            return
        if place:
            self._apply_settings(place)
            return
        self.save_button.configure(state="normal", text="Сохранить")
        self.settings_status.configure(
            text="Нет связи, попробуйте ещё раз" if error else "Город не найден")


if __name__ == "__main__":
    server = claim_instance()
    if server:
        ctk.set_appearance_mode("dark")
        ctk.set_default_color_theme("blue")
        app = DesktopWidget()
        app.listen(server)
        app.mainloop()
