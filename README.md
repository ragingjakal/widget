# Desktop Widget

Компактный виджет для рабочего стола Windows с курсами валют и погодой.

<p align="center">
  <img width="420" alt="Вкладка «Валюты»" src="https://github.com/user-attachments/assets/3af61f59-5073-4518-92c9-ba2ff544d2de" />
  <img width="420" alt="Вкладка «Погода»" src="https://github.com/user-attachments/assets/93f4b613-ed79-4fbf-b791-3ab09b7c32a5" />
</p>

## Возможности

- **Курсы ЦБ РФ:** USD, EUR, CNY, GBP и KZT с изменением относительно предыдущего курса.
- **Погода:** текущая температура, ветер, влажность, давление и прогноз на 3 дня.
- **Автообновление** каждые 10 минут. Без интернета показываются последние сохранённые данные.
- **Рабочий стол:** виджет прилегает к краям экрана и не прячется по Win+D.
- **Настройки:** город, размер окна и режим «Поверх всех окон».
- **Без консоли:** запускается двойным щелчком.

## Установка

1. Установите [Python](https://www.python.org/downloads/) 3.8 или новее. В установщике отметьте **Add Python to PATH**.
2. Нажмите `Win + R`, введите `cmd` и выполните:

   ```bash
   pip install customtkinter requests
   ```

3. Скачайте `desktop_widget.pyw` и положите его в отдельную папку, например `C:\DesktopWidget`.
4. Запустите файл двойным щелчком и укажите свой город.

### Автозапуск

Нажмите `Win + R`, введите `shell:startup` и поместите в открывшуюся папку ярлык на `desktop_widget.pyw`.

## Управление

| Действие | Как сделать |
| --- | --- |
| Переместить | Перетащить за верхнюю панель |
| Переключить вкладку | Щёлкнуть по вкладке или нажать `←` / `→` |
| Обновить данные | `↻` или `F5` |
| Открыть настройки | `⚙` |
| Закрыть | `✕` |
| Показать скрытое окно | Запустить `desktop_widget.pyw` ещё раз |

## Изменение дизайна

### Было

<p>
  <img width="420" alt="Старый дизайн, первый экран" src="https://github.com/user-attachments/assets/85bd1575-5702-4588-840f-219e7b1051ae" />
  <img width="420" alt="Старый дизайн, второй экран" src="https://github.com/user-attachments/assets/f9c09deb-73b7-4fd0-9f5c-335ae8322117" />
</p>

### Стало

<p>
  <img width="420" alt="Новый дизайн, валюты" src="https://github.com/user-attachments/assets/3af61f59-5073-4518-92c9-ba2ff544d2de" />
  <img width="420" alt="Новый дизайн, погода" src="https://github.com/user-attachments/assets/93f4b613-ed79-4fbf-b791-3ab09b7c32a5" />
</p>

### Вместе

<img width="100%" alt="Сравнение старого и нового дизайна" src="https://github.com/user-attachments/assets/ec34e83d-4721-482a-bacb-b8aa15c87e0f" />

## Источники данных

- Курсы валют: [cbr-xml-daily.ru](https://www.cbr-xml-daily.ru)
- Погода и поиск города: [Open-Meteo](https://open-meteo.com) (бесплатно для некоммерческого использования)

Настройки хранятся в `widget_config.json`, последние данные в `widget_cache.json`. Оба файла создаются рядом с виджетом.
