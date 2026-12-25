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

import lang
import modules
from lang import tr

Image = None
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
BG, CARD = ("#F3F3F3", "#141414"), ("#FFFFFF", "#212121")
LINE, TEXT = ("#EAEAEA", "#303030"), ("#202020", "#F5F5F5")
MUTED, ACCENT = ("#555555", "#BEBEBE"), ("#262626", "#EAEAEA")
UP, DOWN = ("#08694F", "#98D6B5"), ("#AB354B", "#FFA4A4")
ERROR = ("#984900", "#FFC078")
GAIN = ("#E6F3EB", "#23312A")
LOSS = ("#FFE8ED", "#392727")
TINT = ("#DCDCDC", "#393939")
HOVER = ("#D0D0D0", "#444444")
ACTIVE_HOVER = ("#444444", "#CACACA")


def pick(color):
    """Один цвет под текущую тему: для Canvas, который не понимает пары."""
    return color[ctk.get_appearance_mode() == "Dark"]


FONT = "Segoe UI"

MIN_W, MIN_H, MAX_W, MAX_H = 280, 260, 450, 460
TABS = {"currency": "Валюты", "crypto": "Крипто", "weather": "Погода", "notes": "Заметки",
        "tasks": "Задачи", "system": "Система",
        "timer": "Таймер"}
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


def find_city(name, language):
    data = get_json("https://geocoding-api.open-meteo.com/v1/search",
                    name=name, count=1, language=language)
    if not data.get("results"):
        return None
    place = data["results"][0]
    return {"city": place["name"], "lat": place["latitude"],
            "lon": place["longitude"]}


def fetch_currency(_config):
    data = get_json("https://www.cbr-xml-daily.ru/daily_json.js")
    try:  # английские названия из справочника ЦБ
        with make_session() as session:
            xml = session.get("https://www.cbr.ru/scripts/XML_valFull.asp",
                              timeout=(4, 8)).content
        english = {i.get("ID"): i.findtext("EngName")
                   for i in ET.fromstring(xml).findall("Item")}
    except (requests.RequestException, ET.ParseError):
        english = {}
    rows = []
    for code in sorted(data["Valute"]):
        item = data["Valute"][code]
        rows.append({"code": code, "id": item["ID"], "name": item["Name"],
                     "en": english.get(item["ID"], code), "nominal": item["Nominal"],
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


COINS = {"bitcoin": "BTC", "ethereum": "ETH", "binancecoin": "BNB",
         "solana": "SOL", "ripple": "XRP", "dogecoin": "DOGE",
         "the-open-network": "TON"}


def fetch_crypto(_config):
    data = get_json("https://api.coingecko.com/api/v3/simple/price",
                    ids=",".join(COINS), vs_currencies="usd",
                    include_24hr_change="true")
    return {"rows": [(code, data[i]["usd"], data[i].get("usd_24h_change") or 0)
                     for i, code in COINS.items() if i in data]}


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
    return ctk.CTkLabel(parent, text=tr(text), text_color=color, height=size + 8,
                        font=(FONT, size, "bold" if bold else "normal"), **kw)


# ---------- Интерфейс ----------

modules.setup(label=label, BG=BG, LINE=LINE, TEXT=TEXT, MUTED=MUTED,
              ACCENT=ACCENT, ACTIVE_HOVER=ACTIVE_HOVER,
              TINT=TINT, HOVER=HOVER, ERROR=ERROR)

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
        lang.current = self.config_data.get("lang", "ru")
        metrics = self.config_data.get("metrics")
        if metrics is not None and not self.config_data.get("gpu_added"):
            metrics.insert(1, "gpu")
        self.config_data["gpu_added"] = True
        ctk.set_appearance_mode(self.config_data.get("theme", "dark"))
        self.data = read_json(CACHE_FILE)
        self.enabled = [k for k in self.config_data.get(
            "modules", ["currency", "weather", "notes"]) if k in TABS] or ["currency"]
        self.errors = {}
        self.results = queue.Queue()
        self.busy = set()
        self.tab = self.enabled[0]
        self.page = None
        self.animation = None
        self._pending_tab = None
        self._pending_redraw = False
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
        self.attributes("-alpha", 1.0)
        self.attributes("-topmost", self.config_data.get("topmost", False))
        self.pos = (self.config_data.get("x", 100),
                    self.config_data.get("y", 100))
        self._place()

        self._build_top_bar()
        self.body = ctk.CTkFrame(self, fg_color="transparent")
        self.body.pack(fill="both", expand=True, padx=10, pady=(0, 8))

        self._build_grips()
        self.bind("<Left>", lambda e: self._arrow(e, -1))
        self.bind("<Right>", lambda e: self._arrow(e, 1))
        self.bind("<F5>", lambda e: self.refresh())

        if IS_WINDOWS:
            self.after(50, self._setup_window)

        if "weather" not in self.enabled or "lat" in self.config_data:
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

    def _height(self):
        return self.win_h

    def _place(self):
        height = self.win_h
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
                             event.y_root - self._drag[1], self._height())
        self.geometry("+{}+{}".format(*self.pos))

    def _build_grips(self):
        self._resize_start = None
        for edge, cursor in (("n", "sb_v_double_arrow"), ("s", "sb_v_double_arrow"),
                             ("e", "sb_h_double_arrow"), ("w", "sb_h_double_arrow"),
                             ("nw", "size_nw_se"), ("se", "size_nw_se"),
                             ("ne", "size_ne_sw"), ("sw", "size_ne_sw")):
            corner = len(edge) == 2
            if corner and sys.platform != "win32":
                cursor = {"nw": "top_left_corner", "se": "bottom_right_corner",
                          "ne": "top_right_corner", "sw": "bottom_left_corner"}[edge]
            size = 10 if corner else 6
            grip = ctk.CTkFrame(self, width=size, height=size, corner_radius=0,
                                fg_color=BG, cursor=cursor)
            grip.place(anchor=edge, relx=1 if "e" in edge else 0 if "w" in edge else .5,
                       rely=1 if "s" in edge else 0 if "n" in edge else .5,
                       relwidth=1 if edge in ("n", "s") else None,
                       relheight=1 if edge in ("e", "w") else None)
            grip._canvas.configure(cursor=cursor)
            grip.bind("<ButtonPress-1>", lambda e, side=edge: self._begin_resize(e, side))
            grip.bind("<B1-Motion>", self._resize_window)
            grip.bind("<ButtonRelease-1>", self._finish_resize)

    def _begin_resize(self, event, edge):
        self._resize_start = (edge, event.x_root, event.y_root, self.winfo_x(),
                              self.winfo_y(), self.win_w, self.win_h,
                              self._get_window_scaling())

    def _resize_window(self, event):
        if not self._resize_start:
            return
        edge, mx, my, x, y, width, height, scale = self._resize_start
        dx = round((event.x_root - mx) / scale)
        dy = round((event.y_root - my) / scale)
        dw = dx if "e" in edge else -dx if "w" in edge else 0
        dh = dy if "s" in edge else -dy if "n" in edge else 0
        left, top, right, bottom = self._work_area(x, y)
        available_w = x - left + round(width * scale) if "w" in edge else right - x
        available_h = y - top + round(height * scale) if "n" in edge else bottom - y
        self.win_w = self._clamp(width + dw, MIN_W, min(MAX_W, round(available_w / scale)))
        self.win_h = self._clamp(height + dh, MIN_H, min(MAX_H, round(available_h / scale)))
        if "w" in edge:
            x += round((width - self.win_w) * scale)
        if "n" in edge:
            y += round((height - self.win_h) * scale)
        self.pos = self._fit(x, y, self.win_h)
        self._place()

    def _finish_resize(self, event):
        if not self._resize_start:
            return
        width = self._resize_start[5]
        self._resize_start = None
        self._save_config()
        if not self.in_settings and width != self.win_w:
            self._mark_tabs()
            if self.tab in ("currency", "weather"):
                self._redraw()

    def _close(self):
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
            pystray.MenuItem(lambda _: tr("Показать / скрыть"), send("toggle"), default=True),
            pystray.MenuItem(lambda _: tr("Обновить"), send("refresh")),
            pystray.MenuItem(lambda _: tr("Выход"), send("quit")))
        self.tray = pystray.Icon("widget", image, "Виджет", menu)
        threading.Thread(target=self.tray.run, daemon=True).start()

    def _icon_button(self, parent, text, command, hover=HOVER):
        button = ctk.CTkButton(parent, text=text, command=command, width=28,
                               height=26, fg_color="transparent",
                               hover_color=hover, text_color=MUTED,
                               font=(FONT, 14))
        if Image:
            key = {"✕": "close", "⚙": "settings", "↻": "refresh"}[text]
            button.configure(image=self._icon(key, MUTED), text="", corner_radius=9)
        button.pack(side="right", padx=1)
        return button

    def _build_top_bar(self):
        bar = ctk.CTkFrame(self, fg_color="transparent", height=36)
        bar.pack(fill="x", padx=10, pady=(6, 5))
        self.title_label = title = label(bar, "", 17, bold=True)
        self.emblem = label(bar, "", 14, ACCENT, True, width=28,
                            fg_color=TINT, corner_radius=9)
        self.emblem.pack(side="left")
        title.pack(side="left", padx=6)
        self._icon_button(bar, "✕", self._hide)
        self._icon_button(bar, "⚙", self.show_settings)
        self._icon_button(bar, "↻", self.refresh)
        for widget in (bar, title, self.emblem):
            widget.bind("<ButtonPress-1>", self._start_drag)
            widget.bind("<B1-Motion>", self._on_drag)
            widget.bind("<ButtonRelease-1>", lambda e: self._save_config())

    def _clear_body(self):
        self._pending_tab = None
        self._pending_redraw = False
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

        self._build_tabs()

        self.status = label(self.body, "", 10, MUTED)

        self.viewport = ctk.CTkFrame(self.body, fg_color=CARD, corner_radius=12)
        self.viewport.pack(fill="both", expand=True)
        self.page = self._make_page()
        self.page.place(relx=0, rely=0.02, relwidth=1, relheight=0.96)
        self._update_status()

    def _set_heading(self, key):
        self.title_label.configure(text=tr(TABS.get(key, "Настройки")))
        if Image:
            self.emblem.configure(image=self._icon(key, ACCENT))
        else:
            self.emblem.configure(text=self.title_label.cget("text")[:1])

    @staticmethod
    def _icon(key, color):
        """Значок вкладки, нарисованный линиями (сетка 48x48)."""
        def draw(value):
            image = Image.new("RGBA", (48, 48))
            d = ImageDraw.Draw(image)
            style = {"fill": value, "width": 5, "joint": "curve"}
            line = lambda *p: d.line(p, **style)
            ring = lambda *p: d.ellipse(p, outline=value, width=5)
            box = lambda *p: d.rounded_rectangle(p, 6, outline=value, width=5)
            if key == "close":
                line(11, 11, 37, 37)
                line(37, 11, 11, 37)
            elif key == "refresh":
                d.arc((6, 6, 42, 42), 25, 318, value, 5)
                line(38, 4, 38, 16, 26, 16)
            elif key == "settings":
                for y, x in ((10, 16), (24, 32), (38, 19)):
                    line(4, y, x - 5, y)
                    line(x + 5, y, 44, y)
                    ring(x - 6, y - 6, x + 6, y + 6)
            elif key == "currency":
                line(5, 33, 18, 19, 26, 27, 43, 9)
                line(29, 9, 43, 9, 43, 23)
                line(5, 41, 43, 41)
            elif key == "crypto":
                line(24, 3, 43, 25, 24, 45, 5, 25, 24, 3)
                line(5, 25, 24, 31, 43, 25)
                line(24, 5, 24, 30)
            elif key == "weather":
                ring(15, 15, 33, 33)
                for p in ((24, 2, 24, 8), (24, 40, 24, 46), (2, 24, 8, 24), (40, 24, 46, 24),
                          (8, 8, 13, 13), (35, 35, 40, 40), (40, 8, 35, 13), (13, 35, 8, 40)):
                    line(*p)
            elif key == "notes":
                box(9, 5, 39, 43); line(16, 17, 32, 17); line(16, 26, 32, 26); line(16, 35, 25, 35)
            elif key == "tasks":
                box(6, 6, 42, 42); line(14, 25, 21, 32, 34, 16)
            elif key == "system":
                line(2, 26, 11, 26, 18, 7, 29, 41, 36, 21, 46, 21)
            else:
                ring(6, 8, 42, 44); line(24, 16, 24, 27, 32, 31); line(19, 3, 29, 3)
            return image
        return ctk.CTkImage(draw(color[0]), draw(color[1]), size=(18, 18))

    def _build_tabs(self):
        dock = ctk.CTkFrame(self.body, fg_color=CARD, corner_radius=13)
        dock.pack(side="bottom", fill="x", pady=(4, 0))
        self.tab_buttons = {}
        for i, key in enumerate(self.enabled):
            dock.grid_columnconfigure(i, weight=1, uniform="tabs")
            button = ctk.CTkButton(
                dock, width=26, height=28, corner_radius=10, border_spacing=0,
                font=(FONT, 11, "bold"), command=lambda k=key: self._select(k))
            button.grid(row=0, column=i, sticky="ew", padx=3, pady=3)
            self.tab_buttons[key] = button
        self._mark_tabs()

    def _mark_tabs(self):
        self._set_heading(self.tab)
        for key, button in self.tab_buttons.items():
            active = key == self.tab
            caption = tr(TABS[key])
            if Image:
                button.configure(image=self._icon(key, BG if active else MUTED))
                caption = caption if len(self.enabled) <= 3 and self.win_w >= 330 else ""
            else:
                caption = caption[:2]
            button.configure(text=caption, text_color=BG if active else MUTED,
                             fg_color=ACCENT if active else CARD,
                             hover_color=ACTIVE_HOVER if active else HOVER)

    def _select(self, key):
        if key == self.tab:
            self._pending_tab = None
        else:
            order = self.enabled.index
            self._switch(key, 1 if order(key) > order(self.tab) else -1)

    def _arrow(self, event, direction):
        if self.in_settings or event.widget.winfo_class() in ("Entry", "Text"):
            return
        keys = self.enabled
        current = self._pending_tab[0] if self._pending_tab else self.tab
        key = keys[(keys.index(current) + direction) % len(keys)]
        if key == self.tab:
            self._pending_tab = None
        else:
            self._switch(key, direction)

    def _switch(self, key, direction):
        if self.animation:
            self._pending_tab = (key, direction)
            return
        self.tab, self.chart = key, None
        self.focus_set()
        self._mark_tabs()
        old, new = self.page, self._make_page()
        self._update_status()

        new.place(relx=direction, rely=0.02, relwidth=1, relheight=0.96)

        def animate(start=None):
            now = time.perf_counter()
            if start is None:
                start = now
            # Плавный разгон и торможение независимо от частоты кадров.
            t = min(1.0, (now - start) / 0.24)
            progress = t * t * (3 - 2 * t)
            old.place(relx=-direction * progress)
            new.place(relx=direction * (1 - progress))
            if t < 1:
                self.animation = self.after(12, animate, start)
                return

            self.page, self.animation = new, None
            old.destroy()
            pending, self._pending_tab = self._pending_tab, None
            redraw, self._pending_redraw = self._pending_redraw, False
            if pending:
                self._switch(*pending)
            elif redraw:
                self._redraw()

        self.animation = self.after_idle(animate)

    def _make_page(self):
        page = ctk.CTkFrame(self.viewport, fg_color=CARD, corner_radius=12)
        data = self.data.get(self.tab)
        if self.tab == "notes":
            self._draw_notes(page)
        elif self.tab in modules.DRAW:
            modules.DRAW[self.tab](self, page)
        elif self.tab == "currency" and self.chart:
            self._draw_chart(page, self.chart)
        elif not data:
            text = self.errors.get(self.tab, "Загрузка…")
            label(page, text, 12, MUTED, wraplength=220).pack(expand=True)
        elif self.tab == "crypto":
            self._draw_crypto(page, data)
        elif self.tab == "currency":
            self._draw_currency(page, data)
        else:
            self._draw_weather(page, data)
        return page

    def _draw_currency(self, page, data):
        by_code = {r["code"]: r for r in data["rows"]}
        rows = [by_code[c] for c in self.config_data.get("currencies", CURRENCIES)
                if c in by_code]
        if len(rows) > 5:
            page_box = ctk.CTkScrollableFrame(page, fg_color="transparent", height=20)
            page_box.pack(fill="both", expand=True, padx=2, pady=4)
            page = page_box
        page.grid_columnconfigure(0, weight=1)
        for i, item in enumerate(rows):
            code = item["code"]
            name = item.get("en" if lang.current == "en" else "name") or ""
            unit = f"{item['nominal']} {code}" if item["nominal"] > 1 else code
            diff = round(item["diff"], 2)
            self._quote(page, i, unit, f"{item['value']:.2f} ₽", diff,
                        f"{diff:+.2f}", name, code)

    def _quote(self, page, index, unit, price, change, delta, name="", code=None):
        page.grid_rowconfigure(index, weight=1)
        row = ctk.CTkFrame(page, fg_color=CARD, corner_radius=8, height=20)
        row.grid(row=index, column=0, sticky="nsew", padx=5)
        row.grid_columnconfigure(1, weight=1)
        row.grid_rowconfigure(0, weight=1)
        color, tint = ((UP, GAIN) if change > 0 else
                       (DOWN, LOSS) if change < 0 else (MUTED, LINE))
        symbol = label(row, unit, 11, ACCENT, True, width=38,
                       fg_color=TINT, corner_radius=6)
        symbol.grid(row=0, column=0, padx=(3, 5))
        # Keep the price and daily change visible even with long currency names.
        limit = max(0, (self.win_w - 214 - max(0, len(unit) - 3) * 7
                        - (22 if isinstance(page, ctk.CTkScrollableFrame) else 0)) // 6)
        if len(name) > limit:
            name = name[:limit - 1] + "…" if limit >= 3 else ""
        detail = label(row, name, 10, MUTED, width=1, anchor="w")
        detail.grid(row=0, column=1, sticky="ew")
        value = label(row, price, 13, TEXT, True)
        value.grid(row=0, column=2, padx=5)
        badge = label(row, delta, 11, color, True, width=54,
                      fg_color=tint, corner_radius=6)
        badge.grid(row=0, column=3, padx=(0, 3))
        if code:
            def highlight(event):
                row.configure(fg_color=TINT if event.type == tk.EventType.Enter else CARD)

            for widget in (row, symbol, detail, value, badge):
                widget.configure(cursor="hand2")
                widget.bind("<Button-1>", lambda e: self._open_chart(code))
                widget.bind("<Enter>", highlight)
                widget.bind("<Leave>", highlight)

    def _draw_crypto(self, page, data):
        page.grid_columnconfigure(0, weight=1)
        for i, (code, price, change) in enumerate(data["rows"]):
            shown = f"${price:,.2f}" if price >= 1 else f"${price:.4f}"
            self._quote(page, i, code, shown, change, f"{change:+.1f}%")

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
        ctk.CTkButton(head, text=tr("‹ Назад"), width=60, height=22, fg_color=LINE,
                      text_color=TEXT, hover_color=CARD,
                      command=self._close_chart).pack(side="left")
        label(head, f"{code}, {tr('30 дней')}", 12, bold=True).pack(side="right", padx=4)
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

            text(pad, 0, f"{tr('макс.')} {high:.2f} ₽", "nw")
            text(w - pad, 0, f"{tr('сейчас')} {values[-1]:.2f} ₽", "ne", TEXT)
            text(pad, h - 15 * scale, f"{tr('мин.')} {low:.2f} ₽", "sw")
            text(pad, h, points[0][0][:5], "sw")
            text(w - pad, h, points[-1][0][:5], "se")

        canvas.bind("<Configure>", draw)

    def _draw_notes(self, page):
        box = ctk.CTkTextbox(page, fg_color=BG, corner_radius=10, border_spacing=8, text_color=TEXT,
                             font=(FONT, 14), wrap="word", height=1)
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
        hero = ctk.CTkFrame(page, fg_color=TINT, corner_radius=11)
        hero.pack(fill="both", expand=True, padx=6, pady=(3, 0))
        hero.grid_columnconfigure(1, weight=1)
        hero.grid_rowconfigure((0, 1, 2), weight=1)
        temp = f"{round(now['temperature_2m']):+d}°"
        label(hero, temp, 30, ACCENT, True).grid(row=0, column=0, rowspan=3, padx=10)
        city = data["city"]
        limit = max(12, (self.win_w - 145) // 9)
        if len(city) > limit:
            city = city[:limit - 1] + "…"
        label(hero, city, 14, TEXT, True, width=1, anchor="w").grid(
            row=0, column=1, sticky="sew")
        label(hero, f"{icon}  {tr(text)}", 11, width=1, anchor="w").grid(
            row=1, column=1, sticky="ew")
        feels = f"{tr('ощущается как')} {round(now['apparent_temperature']):+d}°"
        label(hero, feels, 11, MUTED).grid(row=2, column=1, sticky="nw")
        pressure = now["surface_pressure"] * 0.750062
        label(page, f"{now['wind_speed_10m']:.0f} {tr('м/с')}    ·    "
              f"{now['relative_humidity_2m']}%    ·    "
              f"{pressure:.0f} {tr('мм рт. ст.')}", 11, MUTED).pack(pady=3)

        forecast = ctk.CTkFrame(page, fg_color="transparent")
        forecast.pack(side="bottom", fill="x", padx=6, pady=(0, 3))
        for column, (date, code, high, low) in enumerate(data["days"]):
            forecast.grid_columnconfigure(column, weight=1, uniform="day")
            weekday = WEEKDAYS[time.strptime(date, "%Y-%m-%d").tm_wday]
            cell = ctk.CTkFrame(forecast, fg_color=BG, corner_radius=9)
            cell.grid(row=0, column=column, sticky="ew", padx=2)
            label(cell, f"{tr(weekday)} {describe(code)[0]}", 11, MUTED).pack(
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
                text = f"{tr('Нет обновления. Данные от')} {stamp}"
        elif data:
            text, color = f"{tr('Обновлено')} {stamp}", MUTED
            if self.tab == "currency":
                day = ".".join(reversed(data["date"].split("-")))
                text = f"{tr('Курс ЦБ на')} {day}, {tr('получен')} {stamp[-5:]}"
        else:
            text, color = "", MUTED
        self.status.configure(text=tr(text), text_color=color)
        if text and not self.status.winfo_manager():
            self.status.pack(side="bottom", before=self.viewport, fill="x")
        elif not text:
            self.status.pack_forget()

    def _redraw(self):
        if self.in_settings:
            return
        if self.animation:
            self._pending_redraw = True
            return
        old, self.page = self.page, self._make_page()
        self.page.place(relx=0, rely=0.02, relwidth=1, relheight=0.96)
        old.destroy()
        self._update_status()

    # --- настройки ---

    def show_settings(self):
        if self.in_settings:
            return
        self._set_heading("settings")
        self.in_settings = True
        self._clear_body()
        self._place()

        buttons = ctk.CTkFrame(self.body, fg_color="transparent")
        buttons.pack(side="bottom", pady=(4, 0))
        self.settings_status = label(self.body, "", 11, ERROR)
        self.settings_status.pack(side="bottom")
        self.save_button = ctk.CTkButton(
            buttons, text=tr("Сохранить"), width=124, corner_radius=10,
            fg_color=ACCENT, text_color=BG, hover_color=ACTIVE_HOVER, command=self._save_settings)
        self.save_button.pack(side="left", padx=4)
        if {"modules", "city"} & self.config_data.keys():
            ctk.CTkButton(buttons, text=tr("Назад"), width=80, fg_color=LINE,
                          text_color=TEXT, hover_color=BG,
                          command=self._cancel_settings).pack(side="left", padx=4)
        frame = ctk.CTkScrollableFrame(self.body, fg_color=CARD, height=20)
        frame.pack(fill="both", expand=True)

        def check(parent, text, on, **kw):
            var = ctk.BooleanVar(value=on)
            return var, ctk.CTkCheckBox(parent, text=tr(text), variable=var,
                                        text_color=TEXT, width=70, fg_color=ACCENT,
                                        checkmark_color=BG, hover_color=ACTIVE_HOVER,
                                        checkbox_width=18, checkbox_height=18,
                                        font=(FONT, 12), **kw)

        def small(parent, text, command):
            return ctk.CTkButton(parent, text=tr(text), command=command, height=24,
                                 width=80, fg_color=LINE, hover_color=BG,
                                 text_color=TEXT)

        self.module_vars, self.currency_vars, self.metric_vars = {}, {}, {}
        label(frame, "Модули", 13, ACCENT, True).pack(anchor="w", padx=6, pady=4)
        for key, title in TABS.items():
            holder = ctk.CTkFrame(frame, fg_color=BG, corner_radius=10)
            holder.pack(fill="x", padx=3, pady=2)
            sub = None
            if key in ("currency", "weather", "system"):
                sub = ctk.CTkFrame(holder, fg_color="transparent")

            def toggle(k=key, sub=sub):
                if sub and self.module_vars[k].get():
                    sub.pack(fill="x", padx=(26, 0))
                elif sub:
                    sub.pack_forget()

            var, box = check(holder, title, key in self.enabled, command=toggle)
            box.pack(anchor="w", padx=7, pady=5)
            self.module_vars[key] = var
            if key == "weather":
                self.city_entry = ctk.CTkEntry(sub, fg_color=CARD, text_color=TEXT, border_color=LINE, placeholder_text=tr("Город"), width=180)
                self.city_entry.insert(0, self.config_data.get("city", ""))
                self.city_entry.pack(anchor="w")

                def reset_city():
                    self.city_entry.delete(0, "end")
                    self.city_entry.insert(0, "Москва")

                small(sub, "Сбросить", reset_city).pack(anchor="w", pady=3)
            elif key == "system":
                chosen = self.config_data.get("metrics", modules.METRICS)
                for code, text in modules.METRICS.items():
                    var, box = check(sub, text, code in chosen)
                    box.pack(anchor="w", pady=2)
                    self.metric_vars[code] = var
            elif key == "currency":
                self._currency_picker(sub, small)
            toggle()

        label(frame, "Вид", 13, ACCENT, True).pack(anchor="w", pady=(8, 0))
        self.lang_switch = ctk.CTkSegmentedButton(frame, values=["Русский", "English"],
                                                  text_color=TEXT, fg_color=LINE,
                                                  unselected_color=LINE,
                                                  selected_color=TINT,
                                                  selected_hover_color=HOVER,
                                                  unselected_hover_color=HOVER)
        self.lang_switch.set("English" if lang.current == "en" else "Русский")
        self.lang_switch.pack(pady=4)
        self.topmost, box = check(frame, "Поверх всех окон",
                                  self.config_data.get("topmost", False))
        box.pack(anchor="w", pady=4)
        self.light, box = check(frame, "Светлая тема",
                                self.config_data.get("theme") == "light")
        box.pack(anchor="w", pady=4)

    def _currency_picker(self, parent, small):
        label(parent, "Поиск валюты", 11, MUTED).pack(anchor="w")
        search = ctk.CTkEntry(parent, width=180,
                              fg_color=CARD, border_color=LINE, text_color=TEXT)
        search.pack(anchor="w")
        chosen = self.config_data.get("currencies", CURRENCIES)
        catalog = {r["code"]: r for r in self.data.get("currency", {}).get("rows", [])}
        codes = list(dict.fromkeys([*chosen, *catalog, *CURRENCIES]))
        for code in codes:
            self.currency_vars[code] = ctk.BooleanVar(value=code in chosen)

        controls = ctk.CTkFrame(parent, fg_color="transparent")
        controls.pack(anchor="w", pady=3)
        grid = ctk.CTkFrame(parent, fg_color="transparent")
        grid.pack(anchor="w")
        hint = label(parent, "", 10, MUTED, anchor="w", wraplength=176)
        hint.pack(anchor="w")
        page = 0

        def reset():
            for code, var in self.currency_vars.items():
                var.set(code in CURRENCIES)
            render()

        def render(offset=0):
            nonlocal page
            query = search.get().strip().casefold()
            matches = [code for code in codes if query in " ".join(
                [code, catalog.get(code, {}).get("name") or "",
                 catalog.get(code, {}).get("en") or ""]).casefold()]
            last = max(0, (len(matches) - 1) // 9)
            page = min(last, max(0, page + offset))
            count.configure(text=f"{page + 1}/{last + 1}" if matches else "0/0")
            prev.configure(state="normal" if page else "disabled")
            nxt.configure(state="normal" if page < last else "disabled")
            hint.configure(text="")
            for child in grid.winfo_children():
                child.destroy()
            for i, code in enumerate(matches[page * 9:page * 9 + 9]):
                row = catalog.get(code, {})
                name = row.get("en" if lang.current == "en" else "name") or code
                box = ctk.CTkCheckBox(grid, text=code, variable=self.currency_vars[code],
                                      width=60, height=21, checkbox_width=15, checkbox_height=15,
                                      font=(FONT, 11), fg_color=ACCENT, text_color=TEXT,
                                      hover_color=ACTIVE_HOVER, checkmark_color=BG)
                box.grid(row=i // 3, column=i % 3, sticky="w")
                box.bind("<Enter>", lambda e, title=name: hint.configure(text=title))

        small(controls, "Сбросить", reset).pack(side="left")
        prev = ctk.CTkButton(controls, text="‹", width=25, height=24, fg_color=LINE,
                             text_color=TEXT, hover_color=HOVER, command=lambda: render(-1))
        prev.pack(side="left", padx=(4, 0))
        count = label(controls, "", 10, MUTED, width=42)
        count.pack(side="left")
        nxt = ctk.CTkButton(controls, text="›", width=25, height=24, fg_color=LINE,
                            text_color=TEXT, hover_color=HOVER, command=lambda: render(1))
        nxt.pack(side="left")

        def filter_list(*_):
            nonlocal page
            page = 0
            render()

        query_var = tk.StringVar(master=search)
        search.configure(textvariable=query_var)
        search.bind("<Button-1>", lambda e: search.focus_force(), add="+")
        query_var.trace_add("write", filter_list)
        render()

    def _cancel_settings(self):
        self.show_main()

    def _save_settings(self):
        def chosen(store):
            return [k for k, v in store.items() if v.get()]

        enabled = chosen(self.module_vars)
        name = self.city_entry.get().strip()
        error = None
        if not enabled:
            error = "Включите хотя бы один модуль"
        elif "weather" in enabled and not name:
            error = "Введите название города"
        if error:
            self.settings_status.configure(text=tr(error))
            return
        self.pending = {
            "modules": enabled,
            "lang": "en" if self.lang_switch.get() == "English" else "ru",
            "currencies": chosen(self.currency_vars),
            "metrics": chosen(self.metric_vars),
            "topmost": self.topmost.get(),
            "theme": "light" if self.light.get() else "dark"}
        same = (name == self.config_data.get("city") and "lat" in self.config_data
                and self.pending["lang"] == lang.current)
        if "weather" not in enabled or same:
            self._apply_settings({})
        else:
            self.save_button.configure(state="disabled", text=tr("Поиск…"))
            self._run("city", lambda: find_city(name, self.pending["lang"]))

    def _apply_settings(self, place):
        if place and place["city"] != self.config_data.get("city"):
            self.data.pop("weather", None)
        self.config_data.update(self.pending)
        self.config_data.update(place)
        self.enabled = self.config_data["modules"]
        lang.current = self.config_data["lang"]
        if self.tray:
            self.tray.update_menu()
        if self.tab not in self.enabled:
            self.tab = self.enabled[0]
        self.chart = None
        ctk.set_appearance_mode(self.config_data["theme"])
        self.attributes("-topmost", self.config_data["topmost"])
        if IS_WINDOWS:
            self.after(300, self._pin_to_desktop)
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
        if "crypto" in self.enabled:
            self._run("crypto", lambda: fetch_crypto(config))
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
        self.save_button.configure(state="normal", text=tr("Сохранить"))
        self.settings_status.configure(
            text=tr("Нет связи, попробуйте ещё раз" if error else "Город не найден"))


if __name__ == "__main__":
    server = claim_instance()
    if server:
        ctk.set_appearance_mode("dark")
        ctk.set_default_color_theme("blue")
        app = DesktopWidget()
        app.listen(server)
        app.mainloop()
