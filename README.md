# FbToAudio

Десктопный конвертер книг FB2 в аудиофайлы по главам. Озвучка — Silero TTS v5.6 (русский, 5 голосов), локально на процессоре.

## Возможности

- Выбор `.fb2` или `.fb2.zip` через «Обзор…» или перетаскиванием в окно.
- Список глав с галочками, примерной длительностью и итоговым именем файла.
- Голос (`aidar`, `baya`, `kseniya`, `xenia`, `eugene`), скорость (5 ступеней SSML), кнопка «Прослушать».
- WAV или MP3 (встроенный кодировщик Windows, 64–192 кбит/с); теги MP3: автор, книга, номер трека.
- Имена файлов: `01_Предисловие_<имя>.mp3`, `02_Глава_1_<имя>.mp3` … Всё до первой главы попадает в «Предисловие».
- Уже готовые файлы пропускаются, поэтому после отмены конвертацию можно продолжить.
- Словарь замен `dictionary.txt` рядом с программой: сокращения, английские слова, ударения (`зам+ок`).

## Как устроено

```
src/FbToAudio.Core     разбор FB2, деление на главы, подготовка текста, имена файлов, конвейер
src/FbToAudio.Silero   C#-клиент и Python-воркер (worker/silero_worker.py)
src/FbToAudio.App      WPF-интерфейс, MP3 (NAudio + Media Foundation), теги (TagLibSharp)
tests/FbToAudio.Tests  xUnit
build/publish.ps1      сборка переносимой папки
```

Модель Silero распространяется как `torch.package` с Python-кодом внутри, поэтому синтез идёт в отдельном
процессе Python. Приложение запускает его один раз за сеанс и общается построчным JSON через stdin/stdout.

Подготовка текста (в C#, до синтеза): числа словами («Глава 1» → «Глава первая»), латиница → кириллица,
дефисы внутри слов → пробел, словарь замен, удаление символов, которые модель не читает.
Текст режется на куски до 300 символов: на длинных кусках Silero начинает тараторить.

## Сборка переносимой версии

На Windows x64 с установленным .NET 10 SDK:

```powershell
powershell -ExecutionPolicy Bypass -File build\publish.ps1 -Zip
```

Скрипт кладёт в `artifacts\FbToAudio\`:

- приложение в режиме self-contained — .NET на целевой машине не нужен;
- `python\` — встраиваемый Python 3.15 с torch (CPU) и numpy, плюс DLL среды MSVC;
- `models\v5_6_ru.pt` — модель Silero (≈140 МБ);
- `worker\silero_worker.py`, `dictionary.txt`.

Папку или `FbToAudio.zip` можно скопировать на другой компьютер: устанавливать ничего не нужно.
Размер — около 1 ГБ, большую часть занимает torch.

Если модели рядом с программой нет, приложение предложит скачать её в `%LOCALAPPDATA%\FbToAudio\models`.

## Запуск из исходников

```powershell
py -m pip install torch numpy --index-url https://download.pytorch.org/whl/cpu
dotnet run --project src\FbToAudio.App
```

Без папки `python\` рядом с exe используется `python` из PATH. Другой интерпретатор можно указать
в `%LOCALAPPDATA%\FbToAudio\settings.json`: `"PythonPath": "C:\\Python315\\python.exe"`.

## Тесты

```powershell
dotnet test
```

Тесты воркера запускают настоящий `silero_worker.py` с поддельной моделью (`tests/FbToAudio.Tests/fake_worker.py`):
им нужен Python с torch, но не сама модель. Интерпретатор можно задать переменной `FBTOAUDIO_TEST_PYTHON`;
без torch эти тесты пропускаются.

## Лицензия модели

Silero TTS распространяется по CC BY-NC-SA 4.0: только некоммерческое использование, с указанием авторства.
