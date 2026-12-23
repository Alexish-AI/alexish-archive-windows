# Сторонние компоненты

Лицензия MIT приложения не заменяет лицензии его зависимостей. Ниже состав предварительной сборки. Проверка установки на чистой Windows остаётся обязательной перед стабильным выпуском.

| Компонент | Назначение | Условия |
| --- | --- | --- |
| .NET / ASP.NET Core / Windows Desktop 10.0.12 | Выполнение самодостаточного приложения | MIT и уведомления Microsoft; файлы LICENSE.txt и ThirdPartyNotices.txt runtime |
| Npgsql 10.0.3 | Доступ к PostgreSQL | PostgreSQL License, Copyright (c) 2002–2025 Npgsql; точный текст в licenses/Npgsql-LICENSE.txt |
| SSH.NET 2026.0.1 | Передача резервных копий по SFTP | MIT; `licenses/SSH.NET-LICENSE.txt` |
| BouncyCastle.Cryptography 2.7.0 | Криптография SSH.NET | MIT; `licenses/BouncyCastle-LICENSE.txt` |
| PostgreSQL 18.6, сборка EDB | Собственная база | server_license.txt и commandlinetools_3rd_party_licenses.txt из архива поставщика; включают зависимости сборки |
| NSIS 3.13 | Создание установщика | Лицензии NSIS и включённых модулей; компилятор не устанавливается пользователю |
| markdown-it 15.0.2 | Локальное отображение Markdown | MIT; licenses/markdown-it-LICENSE.txt |
| DOMPurify 3.4.16 | Очистка разметки сообщений | Используется вариант Apache-2.0 из двойной лицензии Apache-2.0 OR MPL-2.0; licenses/dompurify-LICENSE.txt |
| KaTeX 0.19.0 | Локальное отображение формул и шрифты | MIT; licenses/katex-LICENSE.txt |
| PDF.js 6.5.438 | Разбор PDF, текстовый слой и вывод на canvas | Apache-2.0; исходные лицензии карт, шрифтов и декодеров сохранены в `wwwroot/vendor/pdfjs` |

Точные тексты лицензий и уведомлений .NET, ASP.NET Core, Windows Desktop, Npgsql и NSIS находятся в каталоге `licenses`. Текст Npgsql получен из того же коммита, который указан в метаданных пакета 10.0.3. Лицензии PostgreSQL и его включённых зависимостей копируются из архива поставщика вместе с базой.

## Интеграция с DeepSeek Harness

Плагин `integrations/deepseek-harness` не входит в установщик архива и поставляется отдельным локальным bundle. Для установки без сборки и сети в нём сохранены две MIT-библиотеки из состава DSH 0.3.0-rc.2:

| Компонент | Назначение | Условия |
| --- | --- | --- |
| `@deepseek-ai/schemastery` 3.20.0 | Схема конфигурации хост-плагина | MIT; `integrations/deepseek-harness/vendor/schemastery/LICENSE` |
| `@deepseek-ai/cosmokit` 1.10.0 | Зависимость schemastery | MIT; `integrations/deepseek-harness/vendor/cosmokit/LICENSE` |

Исходный код и лицензии взяты из установленной версии DSH. Единственное изменение — относительный импорт cosmokit из schemastery.

Официальные источники [Npgsql](https://github.com/npgsql/npgsql), [PostgreSQL Windows](https://www.postgresql.org/download/windows/), [.NET](https://github.com/dotnet/runtime), [NSIS](https://nsis.sourceforge.io/License), [SSH.NET](https://www.nuget.org/packages/SSH.NET/2026.0.1), [BouncyCastle](https://www.nuget.org/packages/BouncyCastle.Cryptography/2.7.0).

Microsoft Visual C++ Redistributable в сборку не включён. Если нужных библиотек нет, установщик скачивает официальный установщик Microsoft, проверяет его цифровую подпись и открывает его с отдельными условиями Microsoft. Системные DLL с компьютера разработчика не распространяются.
