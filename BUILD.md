# Сборка из исходников

Нужны Windows 11, [.NET SDK 10](https://dotnet.microsoft.com/download/dotnet/10.0) и Python 3.11. Команды для PowerShell, из корня репозитория.

1. Виджет:

   ```powershell
   dotnet publish Kapla.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o obj\publish
   New-Item -ItemType Directory -Force dist | Out-Null
   Copy-Item obj\publish\Kapla.exe dist
   Copy-Item obj\publish\extension dist -Recurse -Force
   ```

2. DragShift (точные версии библиотек в `dragshift\build-versions.txt`):

   ```powershell
   cd dragshift
   pip install -r requirements.txt pyinstaller
   pyinstaller DragShift.spec --noconfirm --distpath ..\obj\dragshift
   cd ..
   Copy-Item obj\dragshift\DragShift dist\dragshift -Recurse
   Copy-Item dragshift\LICENSE, dragshift\build-versions.txt dist\dragshift
   ```

3. Установщик `dist\Kapla-Setup.exe`:

   ```powershell
   powershell -ExecutionPolicy Bypass -File installer\build.ps1
   ```

## Что где лежит

| Папка | Что внутри |
|---|---|
| корень | Виджет на C# и WPF |
| `extension` | Расширение для Chrome, Edge и Brave |
| `installer` | Установщик и 7-Zip для него |
| `dragshift` | Исходники [DragShift](https://github.com/llamaboi55/DragShift) с небольшими изменениями |

Как всё устроено и почему сделано именно так: [ТЗ.md](ТЗ.md).

## Чужие компоненты и лицензии

- [DragShift](https://github.com/llamaboi55/DragShift): MIT, `dragshift/LICENSE`. В его сборку входит PyMuPDF под лицензией AGPL.
- 7-Zip: GNU LGPL, `installer/7zip/License.txt`.
- Ical.Net: MIT.
