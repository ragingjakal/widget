import ctypes
import json
import os
import threading
import time
import customtkinter as ctk
import requests

ctk.set_appearance_mode("dark")
ctk.set_default_color_theme("blue")

BASE_DIR = os.path.dirname(os.path.abspath(__file__))
CONFIG_FILE = os.path.join(BASE_DIR, "widget_config.json")

class DesktopWidget(ctk.CTk):

    def __init__(self):
        super().__init__()

        self.config_data = self._load_config()

        self.overrideredirect(True)
        self.after(50, self._hide_from_taskbar)
        self.minsize(250, 210)
        self.attributes("-alpha", 0.92)

        self.win_w = self.config_data.get("width", 280)
        self.win_h = self.config_data.get("height", 255)
        pos_x = self.config_data.get("x", 100)
        pos_y = self.config_data.get("y", 100)
        self.geometry(f"{self.win_w}x{self.win_h}+{pos_x}+{pos_y}")

        self._drag_x = 0
        self._drag_y = 0
        self.screens = ["currency", "weather"]
        self.screen_titles = {"currency": "Курсы валют", "weather": "Погода"}
        self.current_idx = 0
        self.is_animating = False
        self._auto_update_started = False

        self.data_cache = {
            "currency": "Загрузка курсов...",
            "weather": "Загрузка погоды...",
        }

        self._build_top_bar()

        self.main_container = ctk.CTkFrame(self, fg_color="transparent")
        self.main_container.pack(fill="both", expand=True)

        self.bind("<Left>", lambda e: self.slide_screen(-1))
        self.bind("<Right>", lambda e: self.slide_screen(1))

        if "city" not in self.config_data:
            self.show_settings_screen(is_first_run=True)
        else:
            self.show_main_screen()

    def _hide_from_taskbar(self):
        GWL_EXSTYLE = -20
        WS_EX_APPWINDOW = 0x00040000
        WS_EX_TOOLWINDOW = 0x00000080

        hwnd = ctypes.windll.user32.GetParent(self.winfo_id())
        if hwnd == 0:
            hwnd = self.winfo_id()

        style = ctypes.windll.user32.GetWindowLongW(hwnd, GWL_EXSTYLE)
        style = (style & ~WS_EX_APPWINDOW) | WS_EX_TOOLWINDOW
        ctypes.windll.user32.SetWindowLongW(hwnd, GWL_EXSTYLE, style)

        self.withdraw()
        self.after(10, self.deiconify)

    def _load_config(self):
        if os.path.exists(CONFIG_FILE):
            try:
                with open(CONFIG_FILE, "r", encoding="utf-8") as f:
                    return json.load(f)
            except Exception:
                return {}
        return {}

    def _save_config(self):
        self.config_data["width"] = self.win_w
        self.config_data["height"] = self.win_h
        self.config_data["x"] = self.winfo_x()
        self.config_data["y"] = self.winfo_y()
        try:
            with open(CONFIG_FILE, "w", encoding="utf-8") as f:
                json.dump(self.config_data, f, ensure_ascii=False, indent=4)
        except Exception:
            pass

    def _build_top_bar(self):
        self.top_bar = ctk.CTkFrame(self, height=30, corner_radius=0)
        self.top_bar.pack(fill="x", side="top")

        self.title_label = ctk.CTkLabel(
            self.top_bar, text="⠿ Виджет", font=("Segoe UI", 12, "bold")
        )
        self.title_label.pack(side="left", padx=8)

        self.close_btn = ctk.CTkButton(
            self.top_bar,
            text="✕",
            width=26,
            height=22,
            fg_color="transparent",
            hover_color="#c42b1c",
            command=self._on_close,
        )
        self.close_btn.pack(side="right", padx=3, pady=2)

        self.settings_btn = ctk.CTkButton(
            self.top_bar,
            text="⚙",
            width=26,
            height=22,
            fg_color="transparent",
            command=lambda: self.show_settings_screen(is_first_run=False),
        )
        self.settings_btn.pack(side="right", padx=2, pady=2)

        self.refresh_btn = ctk.CTkButton(
            self.top_bar,
            text="↻",
            width=26,
            height=22,
            fg_color="transparent",
            command=self.trigger_update,
        )
        self.refresh_btn.pack(side="right", padx=2, pady=2)

        for widget in (self.top_bar, self.title_label):
            widget.bind("<ButtonPress-1>", self._start_drag)
            widget.bind("<B1-Motion>", self._on_drag)
            widget.bind("<ButtonRelease-1>", lambda e: self._save_config())

    def _clear_container(self):
        for widget in self.main_container.winfo_children():
            widget.destroy()

    def show_settings_screen(self, is_first_run=False):
        self._clear_container()

        if not is_first_run:
            self.geometry(f"{max(self.win_w, 270)}x310")

        self.refresh_btn.pack_forget()
        self.settings_btn.pack_forget()

        frame = ctk.CTkFrame(self.main_container, corner_radius=10)
        frame.pack(fill="both", expand=True, padx=10, pady=8)

        header_text = "Настройка виджета" if is_first_run else "Настройки"
        ctk.CTkLabel(
            frame, text=header_text, font=("Segoe UI", 14, "bold")
        ).pack(pady=(6, 4))

        self.city_entry = ctk.CTkEntry(
            frame,
            placeholder_text="Ваш город (например: Москва)",
            width=210,
            height=28,
        )
        self.city_entry.pack(pady=4)

        if "city" in self.config_data:
            self.city_entry.insert(0, self.config_data["city"])

        self.city_entry.bind("<Return>", lambda e: self._search_and_save_city())

        if not is_first_run:
            self.w_label = ctk.CTkLabel(
                frame,
                text=f"Ширина: {self.win_w} px",
                font=("Segoe UI", 11),
                text_color="gray",
            )
            self.w_label.pack(pady=(2, 0))

            self.w_slider = ctk.CTkSlider(
                frame,
                from_=250,
                to=450,
                width=200,
                command=self._preview_width,
            )
            self.w_slider.set(self.win_w)
            self.w_slider.pack(pady=2)

            self.h_label = ctk.CTkLabel(
                frame,
                text=f"Высота: {self.win_h} px",
                font=("Segoe UI", 11),
                text_color="gray",
            )
            self.h_label.pack(pady=(2, 0))

            self.h_slider = ctk.CTkSlider(
                frame,
                from_=210,
                to=400,
                width=200,
                command=self._preview_height,
            )
            self.h_slider.set(self.win_h)
            self.h_slider.pack(pady=2)

        self.settings_status = ctk.CTkLabel(
            frame, text="", font=("Segoe UI", 11), text_color="#ff6b6b"
        )
        self.settings_status.pack(pady=2)

        btn_frame = ctk.CTkFrame(frame, fg_color="transparent")
        btn_frame.pack(pady=6)

        self.save_city_btn = ctk.CTkButton(
            btn_frame,
            text="Сохранить",
            width=100,
            height=28,
            command=self._search_and_save_city,
        )
        self.save_city_btn.pack(side="left", padx=4)

        if not is_first_run:
            ctk.CTkButton(
                btn_frame,
                text="Назад",
                width=80,
                height=28,
                fg_color="#3a3a3a",
                hover_color="#4a4a4a",
                command=self.show_main_screen,
            ).pack(side="left", padx=4)

    def _preview_width(self, value):
        self.win_w = int(value)
        self.w_label.configure(text=f"Ширина: {self.win_w} px")
        self.geometry(f"{max(self.win_w, 270)}x310")

    def _preview_height(self, value):
        self.win_h = int(value)
        self.h_label.configure(text=f"Высота: {self.win_h} px")

    def _search_and_save_city(self):
        city_name = self.city_entry.get().strip()
        if not city_name:
            self.settings_status.configure(
                text="Введите название города!", text_color="#ff6b6b"
            )
            return

        if city_name == self.config_data.get("city"):
            self._save_config()
            self.show_main_screen()
            return

        self.save_city_btn.configure(state="disabled", text="Поиск...")
        self.settings_status.configure(
            text="Ищем город...", text_color="gray"
        )

        def worker():
            try:
                url = "https://" + "nominatim." + "openstreetmap.org" + "/search"
                params = {
                    "q": city_name,
                    "format": "json",
                    "limit": 1,
                    "accept-language": "ru",
                }
                headers = {"User-Agent": "MyDesktopWidget/1.0"}
                res = requests.get(
                    url, params=params, headers=headers, timeout=8
                ).json()

                if not res:
                    self.after(
                        0, lambda: self._on_city_error("Город не найден.")
                    )
                    return

                place = res[0]
                self.config_data["city"] = place.get("name", city_name)
                self.config_data["lat"] = float(place["lat"])
                self.config_data["lon"] = float(place["lon"])
                self._save_config()
                self.after(0, self.show_main_screen)
            except Exception as e:
                self.after(
                    0, lambda: self._on_city_error(f"Ошибка: {type(e).__name__}")
                )

        threading.Thread(target=worker, daemon=True).start()

    def _on_city_error(self, msg):
        self.save_city_btn.configure(state="normal", text="Сохранить")
        self.settings_status.configure(text=msg, text_color="#ff6b6b")

    def show_main_screen(self):
        self._clear_container()

        self.geometry(f"{self.win_w}x{self.win_h}")

        self.settings_btn.pack(side="right", padx=2, pady=2)
        self.refresh_btn.pack(side="right", padx=2, pady=2)

        self.header_bar = ctk.CTkFrame(
            self.main_container, fg_color="transparent"
        )
        self.header_bar.pack(fill="x", padx=12, pady=(6, 2))

        current_key = self.screens[self.current_idx]
        self.screen_header_label = ctk.CTkLabel(
            self.header_bar,
            text=self.screen_titles[current_key],
            font=("Segoe UI", 14, "bold"),
            text_color="#4da6ff",
        )
        self.screen_header_label.pack(side="left")

        self.dots_label = ctk.CTkLabel(
            self.header_bar,
            text=self._get_dots_text(),
            font=("Segoe UI", 14, "bold"),
            text_color="gray",
        )
        self.dots_label.pack(side="right")

        self.center_row = ctk.CTkFrame(
            self.main_container, fg_color="transparent"
        )
        self.center_row.pack(fill="both", expand=True, padx=4, pady=(2, 8))

        self.prev_btn = ctk.CTkButton(
            self.center_row,
            text="◀",
            width=22,
            fg_color="#2b2b2b",
            hover_color="#3d3d3d",
            command=lambda: self.slide_screen(-1),
        )
        self.prev_btn.pack(side="left", fill="y", padx=(2, 3))

        self.viewport = ctk.CTkFrame(
            self.center_row, corner_radius=10, fg_color="#212121"
        )
        self.viewport.pack(side="left", fill="both", expand=True)

        self.current_card = ctk.CTkLabel(
            self.viewport,
            text=self.data_cache[current_key],
            font=("Consolas", 15),
            justify="left",
            anchor="nw",
            padx=10,
            pady=10,
        )
        self.current_card.place(relx=0.0, rely=0.0, relwidth=1.0, relheight=1.0)

        self.next_btn = ctk.CTkButton(
            self.center_row,
            text="▶",
            width=22,
            fg_color="#2b2b2b",
            hover_color="#3d3d3d",
            command=lambda: self.slide_screen(1),
        )
        self.next_btn.pack(side="right", fill="y", padx=(3, 2))

        if not self._auto_update_started:
            self._auto_update_started = True
            self._start_auto_update()
        else:
            self.trigger_update()

    def _get_dots_text(self):
        return " ".join(
            "●" if i == self.current_idx else "○"
            for i in range(len(self.screens))
        )

    def slide_screen(self, direction):
        if self.is_animating:
            return
        if not hasattr(self, "viewport") or not self.viewport.winfo_exists():
            return

        self.is_animating = True
        new_idx = (self.current_idx + direction) % len(self.screens)
        new_key = self.screens[new_idx]

        start_x = 1.0 if direction > 0 else -1.0
        new_card = ctk.CTkLabel(
            self.viewport,
            text=self.data_cache[new_key],
            font=("Consolas", 15),
            justify="left",
            anchor="nw",
            padx=10,
            pady=10,
        )
        new_card.place(relx=start_x, rely=0.0, relwidth=1.0, relheight=1.0)

        steps = 14
        step_idx = 0

        def animate():
            nonlocal step_idx
            step_idx += 1
            t = step_idx / steps
            progress = 1 - (1 - t) ** 3

            old_x = -direction * progress
            new_x = start_x - direction * progress

            self.current_card.place(relx=old_x, rely=0.0)
            new_card.place(relx=new_x, rely=0.0)

            if step_idx < steps:
                self.after(14, animate)
            else:
                self.current_card.destroy()
                self.current_card = new_card
                self.current_card.place(
                    relx=0.0, rely=0.0, relwidth=1.0, relheight=1.0
                )
                self.current_idx = new_idx
                self.screen_header_label.configure(
                    text=self.screen_titles[new_key]
                )
                self.dots_label.configure(text=self._get_dots_text())
                self.is_animating = False

        animate()

    def _start_drag(self, event):
        self._drag_x = event.x
        self._drag_y = event.y

    def _on_drag(self, event):
        x = self.winfo_x() + event.x - self._drag_x
        y = self.winfo_y() + event.y - self._drag_y

        max_x = max(0, self.winfo_screenwidth() - self.winfo_width())
        max_y = max(0, self.winfo_screenheight() - self.winfo_height() - 45)

        x = max(0, min(x, max_x))
        y = max(0, min(y, max_y))
        self.geometry(f"+{x}+{y}")

    def _on_close(self):
        self._save_config()
        self.destroy()

    def _start_auto_update(self):
        def loop():
            while True:
                if "city" in self.config_data:
                    self._fetch_all_data()
                time.sleep(600)

        threading.Thread(target=loop, daemon=True).start()

    def trigger_update(self):
        threading.Thread(target=self._fetch_all_data, daemon=True).start()

    def _fetch_all_data(self):
        self.data_cache["currency"] = self._get_currency()
        self.data_cache["weather"] = self._get_weather()
        self.after(0, self._refresh_ui_after_fetch)

    def _refresh_ui_after_fetch(self):
        if (
            hasattr(self, "current_card")
            and self.current_card.winfo_exists()
            and not self.is_animating
        ):
            current_key = self.screens[self.current_idx]
            self.current_card.configure(text=self.data_cache[current_key])

    def _get_currency(self):
        try:
            url = "https://cbr-xml-daily.ru" + "/daily_json.js"
            res = requests.get(url, timeout=5).json()
            val = res["Valute"]

            usd = val["USD"]["Value"]
            eur = val["EUR"]["Value"]
            cny = val["CNY"]["Value"]
            gbp = val["GBP"]["Value"]
            kzt = val["KZT"]["Value"] / val["KZT"]["Nominal"]
            rub_to_usd = 1 / usd

            return (
                f"🇺🇸 USD: {usd:.2f} ₽\n"
                f"🇪🇺 EUR: {eur:.2f} ₽\n"
                f"🇨🇳 CNY: {cny:.2f} ₽\n"
                f"🇬🇧 GBP: {gbp:.2f} ₽\n"
                f"🇰🇿 KZT: {kzt:.4f} ₽\n"
                f"──────────────────\n"
                f"🇷🇺 1 RUB = {rub_to_usd:.4f} $"
            )
        except Exception as e:
            return f"Ошибка валют:\n{e}"

    def _get_weather(self):
        try:
            city = self.config_data.get("city", "Москва")
            host = "wttr" + ".in"
            url = f"https://{host}/{city}?format=j1&lang=ru"
            headers = {"User-Agent": "MyDesktopWidget/1.0"}
            res = requests.get(url, headers=headers, timeout=10).json()[
                "current_condition"
            ][0]

            temp_c = int(res["temp_C"])
            temp_f = int(res["temp_F"])
            pressure_mmhg = int(res["pressure"]) * 0.750062
            desc = res["lang_ru"][0]["value"]

            return (
                f"📍 {city}:\n"
                f"{desc}\n\n"
                f"🌡 {temp_c:+d} °C / {temp_f:+d} °F\n\n"
                f"🧭 {pressure_mmhg:.0f} мм рт. ст."
            )
        except Exception as e:
            return f"Ошибка погоды:\n{e}"

if __name__ == "__main__":
    app = DesktopWidget()
    app.mainloop()
