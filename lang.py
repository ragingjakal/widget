current = "ru"
EN = dict(p.split("=", 1) for p in """Виджет=Widget|Валюты=Rates|Крипто=Crypto|Погода=Weather|Заметки=Notes|Задачи=Tasks|Система=System|Таймер=Timer
Настройки=Settings|Модули=Modules|Вид=Appearance|Ширина=Width|Высота=Height|Поверх всех окон=Always on top|Светлая тема=Light theme
Сохранить=Save|Назад=Back|‹ Назад=‹ Back|Поиск…=Searching…|Сброс=Reset|Сбросить=Reset|Старт=Start|Пауза=Pause
Обновление…=Updating…|Загрузка…=Loading…|Обновлено=Updated|Нет обновления. Данные от=Not updated. Data from|Курс ЦБ на=CBR rate for|получен=fetched
Нет подключения к интернету=No internet connection|Сервис не отвечает. Нажмите ↻=Service unavailable. Press ↻|Не удалось загрузить историю курса=Could not load history
Ясно=Clear|Переменная облачность=Partly cloudy|Пасмурно=Overcast|Туман=Fog|Морось=Drizzle|Дождь=Rain|Снег=Snow|Гроза=Thunderstorm|Нет описания=No description
ощущается как=feels like|м/с=m/s|мм рт. ст.=mmHg|Пн=Mon|Вт=Tue|Ср=Wed|Чт=Thu|Пт=Fri|Сб=Sat|Вс=Sun
30 дней=30 days|макс.=max|мин.=min|сейчас=now|мин=min|Город=City|Поиск валюты=Search currency
Новая задача, затем Enter=New task, then Enter|Процессор=CPU|Память=RAM|Диск C:=Disk C:|Батарея=Battery|Видеокарта=GPU|нет данных=no data
Обратный отсчёт=Countdown|Секундомер=Stopwatch|Время вышло=Time is up
Включите хотя бы один модуль=Enable at least one module|Введите название города=Enter a city|Город не найден=City not found|Нет связи, попробуйте ещё раз=No connection, try again
Показать / скрыть=Show / hide|Обновить=Refresh|Выход=Quit""".replace("\n", "|").split("|"))


def tr(text):
    return EN.get(text, text) if current == "en" else text
