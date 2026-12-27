<img src="assets/icon.png" width="96" align="right" alt="">

# ExplorerMC

Файловый менеджер для Windows 11: две панели и клавиши Midnight Commander, а внутри панелей настоящий Проводник с его контекстным меню, перетаскиванием, значками и предпросмотром.

- Две зеркальные панели; узкое окно сначала сжимает боковые полосы, потом прячет вторую панель.
- Просмотр (F3) и правка (F4) прямо в области файлов: текст с подсветкой из VS Code, картинки, PDF, hex.
- Окно открывается меньше чем за 0,1 с, пока в фоне работает резидентный процесс. Первый запуск около 1,5 с.
- У каждой панели запоминаются вид, группировка, сортировка, колонки и их ширина.

## Требования

Windows 11 x64 и [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).

## Установка

Скачай архив со страницы [Releases](https://github.com/MrMinyUkho/emc-slop/releases/latest), распакуй в постоянное место и запусти `emc.exe`. Сборка не подписана, поэтому SmartScreen может предупредить при первом запуске.

## Сборка

Нужны .NET 10 SDK и Visual Studio (или Build Tools) с компонентом «Разработка классических приложений на C++»: линкер нужен для Native AOT.

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

Готовая программа появится в `dist\`, запускать `dist\emc.exe`.

## Параметры запуска

| Команда | Что делает |
|---|---|
| `emc [путь]` | открыть окно |
| `emc --register` | открывать папки, диски и Win+E через emc; запускать фоновый процесс при входе в Windows |
| `emc --unregister` | вернуть как было, то есть системный Проводник |
| `emc --quit` | завершить фоновый процесс |
| `emc --help` | справка |

С `--quiet` регистрация проходит без сообщений, код выхода 0 означает успех.

Регистрация пишет только в `HKEY_CURRENT_USER`, права администратора не нужны, `explorer.exe` не подменяется: рабочий стол и панель задач остаются системными. Через Проводник по-прежнему открываются «Показать в папке» из других программ, явный запуск `explorer.exe`, корзина и другие виртуальные папки.

> **Перед удалением или переносом папки программы выполни `emc --unregister`**, иначе Windows будет искать `emc.exe` на старом месте и папки перестанут открываться. Если это уже случилось, верни программу на место или удали значение по умолчанию у ключей `HKCU\Software\Classes\Directory\shell` и `HKCU\Software\Classes\Drive\shell`, а также ключ `HKCU\Software\Classes\CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}`.

## Клавиши

F1 в программе показывает полный список. Основное:

| Клавиша | Действие |
|---|---|
| Tab | другая панель |
| Enter / Ctrl+PgUp, Backspace | войти в папку / вверх |
| F3 / F4 | просмотр / правка; Shift+F4 открывает в связанной программе |
| F5 / F6 / F7 / F8 | копировать / перенести / создать папку / удалить в корзину |
| Insert, Num +, Num −, Num * | отметить, по маске, снять, обратить |
| Alt+F1 / Alt+F2 | диск левой / правой панели |
| Ctrl+B | показать или скрыть быстрый доступ |
| Ctrl+L / Ctrl+F | путь / фильтр |

## Настройки

`%LOCALAPPDATA%\emc-slop\settings.json`. Чтобы всё сбросить, заверши emc (`emc --quit`) и удали файл.

## Для разработчиков

- [doc/architecture.md](doc/architecture.md): как всё устроено и почему именно так.
- [doc/development.md](doc/development.md): где что менять, как проверять, известные ловушки.

## Лицензия

[MIT](LICENSE). Используются [AvalonEdit](https://github.com/icsharpcode/AvalonEdit), [TextMateSharp](https://github.com/danipen/TextMateSharp) и GregsEx (MIT), [PDFium](https://pdfium.googlesource.com/pdfium/) в [сборке bblanchon](https://github.com/bblanchon/pdfium-binaries) (Apache-2.0). Грамматики и темы подсветки взяты из [VS Code](https://github.com/microsoft/vscode) (MIT). Тексты лицензий лежат в [licenses](licenses), `build.ps1` кладёт их рядом с программой.
