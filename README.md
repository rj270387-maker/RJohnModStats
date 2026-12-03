# RJohnModStats — Desktop API Aggregator & Freelance Feed Monitor

Десктоп-приложение на **C# / WPF (.NET 10)** для асинхронного сбора аналитики по опубликованным проектам из нескольких внешних источников и фонового мониторинга свежих заказов с фриланс-биржи в реальном времени.

![Агрегатор статистики проектов](screenshot.png)

![Монитор свежих заказов](screenshot_kwork.png)

## Основные возможности
* **Агрегация статистики из REST API и веб-источников:**
  * **Nexus Mods API v1:** прямой опрос модификаций по ID и автопоиск новых релизов пользователя (`mod_unique_downloads`, `mod_downloads`, `endorsement_count`) с отслеживанием дельты новых лайков.
  * **GitHub API:** сводка по репозиториям, релизам и статусам Pull Request с авторизацией по Personal Access Token.
  * **Steam Web API:** пакетный POST-запрос к `ISteamRemoteStorage/GetPublishedFileDetails/v1/` для статистики руководств и предметов мастерской.
  * **YouTube:** парсинг `ytInitialData` без использования тяжелого браузерного движка.
* **Монитор ленты заказов (Kwork):**
  * Фильтрация входящего потока по категориям, минимальному бюджету, проценту найма заказчика и списку стоп-слов (`badWords`).
  * Звуковое оповещение (`System.Media.SoundPlayer` + синтез сигнала в `MemoryStream`) и подсветка окна в панели задач (`FlashWindow` через WinAPI) при появлении целевого заказа.
* **Отказоустойчивость и UI:**
  * Адаптивная сетка карточек (`WrapPanel`) с поддержкой изменения размера окна.
  * Локальное кэширование состояния (`cards_cache.json`, `kwork_feed.json`) для мгновенного старта и защиты от сетевых таймаутов.

## Стек технологий
* **Язык и платформа:** C# 13, .NET 10 (Windows)
* **UI:** WPF (XAML)
* **Сеть и данные:** `HttpClient`, `System.Text.Json`, REST API, парсинг HTML/JSON
* **Интеграция с ОС:** Win32 API (`user32.dll` — `FlashWindow`), `System.Media.SoundPlayer`

## Быстрый старт
1. Склонируйте репозиторий:
   ```bash
   git clone https://github.com/rj270387-maker/RJohnModStats.git
   ```
2. Переименуйте `config.example.json` в `config.json` в директории запуска и укажите свои токены (`NexusApiKey`, `GitHubToken`).
3. Соберите и запустите проект:
   ```bash
   dotnet run --configuration Release
   ```
