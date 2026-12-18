# Сторонние компоненты

NetEngine распространяется по лицензии MIT (см. `LICENSE`). В состав входят следующие сторонние компоненты.

## MinHook 1.3.4

- Автор: TsudaKageyu и участники проекта
- Репозиторий: https://github.com/TsudaKageyu/minhook
- Лицензия: BSD 2-Clause
- Где используется: `native/third_party/minhook`, статически линкуется в `shim.dll` (x64 и x86). Применяется для установки хуков на экспорты `ws2_32.dll`.
- Изменения: в `hook.c` поправлен путь include (`include/MinHook.h`) под плоскую раскладку каталога.

Текст лицензии находится в `native/third_party/minhook/LICENSE.txt`.

```
BSD 2-Clause License

Copyright (c) 2009-2017, TsudaKageyu.
All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions are met:

1. Redistributions of source code must retain the above copyright notice, this
   list of conditions and the following disclaimer.
2. Redistributions in binary form must reproduce the above copyright notice,
   this list of conditions and the following disclaimer in the documentation
   and/or other materials provided with the distribution.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS"
AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE
IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE
FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR
SERVICES; LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER
CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE
OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.
```

## Платформенные компоненты

- .NET 9 и WPF / Windows Desktop Runtime — лицензия MIT, © .NET Foundation and Contributors.
- Windows SDK / Winsock / Toolhelp32 / IP Helper — системные библиотеки Windows, распространяются вместе с ОС.

## Инструменты разработки (не входят в поставку)

- CMake, Visual Studio Build Tools (MSVC), xUnit, Microsoft.NET.Test.Sdk — используются только при сборке и тестировании.

## Иконки

Иконки `Assets/app.ico`, `tray-on.ico`, `tray-off.ico` и PNG в `docs/` сгенерированы скриптом `scripts/generate-icons.ps1` и являются частью проекта (MIT).
