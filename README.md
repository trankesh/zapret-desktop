<div align="center">
  <img src="assets/app.png" width="92" height="92" alt="">
  <h1>Zapret Desktop</h1>
  <p>Подбор стратегии Zapret и настройка VPN для отдельных сайтов и приложений Windows</p>
  <p><a href="https://github.com/trankesh/zapret-youtube-discord-gui/releases/download/v1.2.0/Zapret-Desktop-1.2.0-win-x64.exe"><strong>Скачать Zapret Desktop 1.2.0 для Windows x64 · EXE</strong></a></p>
  <p><a href="https://github.com/trankesh/zapret-youtube-discord-gui/releases/download/v1.2.0/Zapret-Desktop-1.2.0-win-x64.zip">ZIP с инструкцией</a> · <a href="https://github.com/trankesh/zapret-youtube-discord-gui/releases/tag/v1.2.0">Что нового</a> · <a href="https://github.com/trankesh/zapret-youtube-discord-gui/releases/download/v1.2.0/SHA256SUMS.txt">SHA-256</a></p>
</div>

**Для запуска достаточно одного EXE.** Внутри уже есть Flowseal 2.0.0 на Zapret 2, sing-box и Xray. Для режима Zapret подписка не нужна. Для VPN понадобится своя подписка или ключ сервера.

**Требования** — Windows 10 x64 от версии 1809 или Windows 11 x64, [.NET Framework 4.8](https://dotnet.microsoft.com/download/dotnet-framework/net48) и учётная запись администратора. У EXE нет цифровой подписи издателя. Скачивайте программу со [страницы релизов этого проекта](https://github.com/trankesh/zapret-youtube-discord-gui/releases).

## Первый запуск

1. Сохраните **`Zapret-Desktop-1.2.0-win-x64.exe`** в удобной папке и откройте его. Подтвердите запрос Windows на запуск от имени администратора.
2. Нажмите **«Пропустить всё и открыть главную»**, чтобы использовать встроенный набор. Если у вас уже есть папка Flowseal, её можно выбрать через **«Настроить по шагам»**.
3. Оставьте режим **«Zapret»** и нажмите **«Подключить»**. Проверьте нужный сайт или голосовой чат.
4. Если сайт не открывается, отключитесь и выберите **«Автоподбор стратегии» → «Начать подбор»**. Дождитесь результатов и снова подключитесь с главной. На время подбора остановите другие программы Zapret и VPN.

**Обновляете программу?** Щёлкните правой кнопкой по значку в трее и выберите **«Выйти из приложения»**. Замените старый EXE новым и один раз запустите его вручную. Настройки и подписки сохранятся. [Если остался старый набор Flowseal](INSTALL.md#как-перейти-на-zapret-2).

<p align="center">
  <a href="docs/screenshots/Home.png"><img src="docs/screenshots/Home.png" width="248" alt="Главный экран с кнопкой подключения и выбором режима"></a>
  <a href="docs/screenshots/StrategyPicker.png"><img src="docs/screenshots/StrategyPicker.png" width="248" alt="Список стратегий Zapret с поиском и избранным"></a>
  <a href="docs/screenshots/Tests.png"><img src="docs/screenshots/Tests.png" width="248" alt="Автоподбор с результатами проверки сайтов"></a>
</p>

## Какой режим выбрать

| Что вы хотите сделать | Режим | Что потребуется |
| --- | --- | --- |
| Открывать сайты с обычным IP-адресом | **Zapret** | Выберите стратегию вручную или запустите автоподбор. |
| Подключаться через свой сервер | **VPN** | Добавьте подписку или ключ и выберите, какой трафик отправлять через VPN. |
| Оставить YouTube на Zapret, а одно приложение пустить через VPN | **Вместе** | Выберите стратегию, сервер и задайте [маршруты](#маршруты). |

Нажмите нижнюю карточку на главной или потяните её вверх. На вкладках **«Стратегия Zapret»** и **«Сервер VPN»** нажмите нужное название. Звёздочка добавляет вариант в избранное. Для смены режима сначала отключитесь.

> [!IMPORTANT]
> В режиме «Вместе» программа продолжит работу, если запустилась только одна часть. Проверьте статус под круглой кнопкой. Если VPN не запустился, трафик может идти напрямую. Kill Switch начинает действовать только после запуска туннеля.

## Как подключить VPN

Откройте **«Настройки → VPN → Добавить подписку или ключ»**. Вставьте ссылку, ключ или QR-код. На главной выберите **«VPN»** или **«Вместе»**. Откройте список серверов и нажмите **«Замерить пинг»** или **«Самый быстрый»**.

По умолчанию в VPN идут только сайты и приложения с соответствующим правилом. Если нужно направить в VPN остальной трафик, в настройках VPN выберите **«Весь трафик, кроме исключений»**. Затем нажмите **«Подключить»**.

[Импорт, проверка сервера, обновление подписки и Kill Switch](docs/VPN.md)

## Маршруты

**YouTube и Discord уже настроены на «Через Zapret».** Это действует в режимах «Zapret» и «Вместе». В режиме «VPN» программа следует настройкам VPN. При обновлении ваши собственные правила сохраняются.

1. Откройте **«Маршруты»**. Для программы выберите **«Приложения → Добавить приложение»**, для сайта — **«Сервисы»** или **«Мои домены»**.
2. Выберите **«Напрямую»**, **«Через Zapret»** или **«Через VPN»**. Если программы нет в списке, найдите её среди запущенных процессов или выберите EXE.
3. Нажмите **«Сохранить изменения»** и переподключитесь. Если программа использует старое соединение, перезапустите её.

Правило приложения действует на все файлы с таким же именем EXE. Когда Windows определяет процесс, его правило важнее правила сайта. Например, если отправить весь браузер через VPN, это повлияет и на сайты, для которых вы выбрали Zapret.

<p align="center">
  <a href="docs/screenshots/Servers.png"><img src="docs/screenshots/Servers.png" width="248" alt="Выбор сервера VPN и замер задержки"></a>
  <a href="docs/screenshots/Routes.png"><img src="docs/screenshots/Routes.png" width="248" alt="YouTube и Discord по умолчанию направлены через Zapret"></a>
  <a href="docs/screenshots/Routes-Apps.png"><img src="docs/screenshots/Routes-Apps.png" width="248" alt="Правила маршрутизации приложений"></a>
</p>

## Если не работает

| Что случилось | Что сделать |
| --- | --- |
| Сайт или голосовой чат не открывается | Откройте **«Проверка → Проверить сеть»**, затем **«Настройки → Приложение → Диагностика подключения»**. |
| Автоподбор не запускается | Остановите другие программы Zapret. Если установлена фоновая служба, [проверьте её настройки](docs/GUIDE.md#автоподбор-стратегии). |
| VPN подключён, но сайт открывается напрямую | Проверьте выбранный режим и правила для приложения и сайта. Сохраните изменения и переподключитесь. |
| Программа просит выбрать папку Flowseal | Укажите её новое расположение или выберите встроенный набор. |
| Крестик не завершает работу | Откройте меню значка в трее и нажмите **«Выйти из приложения»**. Поведение крестика меняется в **«Настройки → Приложение»**. |

Если проблема осталась, [сообщите о ней](https://github.com/trankesh/zapret-youtube-discord-gui/issues). Укажите версии GUI и Flowseal из настроек, версию Windows и шаги для повторения. Не прикладывайте ключи, QR-коды, ссылки на подписки и файлы профиля.

## Инструкции

- [Возможности программы со скриншотами](docs/GUIDE.md) · [Настройка стратегии и YouTube WS](docs/GUIDE.md#как-изменить-стратегию)
- [Hosts и IPSet](HOSTS-GUIDE.md) · [Защищённый DNS](docs/GUIDE.md#hosts-ipset-и-dns) · [Правила для программ и сайтов](docs/GUIDE.md#маршруты)
- [Автозапуск, перенос на другой диск и сброс настроек](INSTALL.md) · [История версий](CHANGELOG.md)

## Авторы и лицензии

Zapret Desktop — независимый проект. Код интерфейса распространяется под [лицензией MIT](LICENSE). Соавтор дизайна — [Feaqqu](https://github.com/Feaqqu).

- [bol-van](https://github.com/bol-van) и участники проектов [zapret](https://github.com/bol-van/zapret) и [Zapret 2](https://github.com/bol-van/zapret2) разработали движки обработки трафика.
- [Flowseal](https://github.com/Flowseal) и участники [zapret-discord-youtube](https://github.com/Flowseal/zapret-discord-youtube) подготовили набор стратегий для Windows.
- VPN работает на [sing-box](https://github.com/SagerNet/sing-box) и [Xray-core](https://github.com/XTLS/Xray-core).

<details>
<summary><b>Все компоненты, авторы и лицензии</b></summary>

| Проект / компонент | Автор / команда | Лицензия и роль |
| --- | --- | --- |
| Zapret Desktop | Участники этого репозитория | [MIT](LICENSE) — собственный код GUI. |
| [Zapret 2 / winws2](https://github.com/bol-van/zapret2), [zapret / winws](https://github.com/bol-van/zapret), [Windows bundle](https://github.com/bol-van/zapret-win-bundle) | **bol-van** и участники | [MIT](licenses/zapret2-MIT.txt). Движок обхода DPI и [winws2 1.0.9](https://github.com/bol-van/zapret2/releases/tag/v1.0.9) для фильтрации по процессам. |
| [zapret-discord-youtube](https://github.com/Flowseal/zapret-discord-youtube) | **Flowseal**, bol-van и участники | [MIT](assets/bundle/LICENSE-Flowseal.txt) — набор конфигов и BAT-инструменты. Встроен официальный архив 2.0.0. |
| [WinDivert](https://github.com/basil00/WinDivert) | **basil00** и участники | LGPLv3 или GPLv2 по выбору. Тексты в [licenses/WinDivert-LICENSE.txt](licenses/WinDivert-LICENSE.txt). Перехват пакетов Windows. |
| [Cygwin](https://cygwin.com/) | Red Hat и участники Cygwin | LGPLv3+ с [Cygwin linking exception](licenses/Cygwin-linking-exception.txt). Библиотека среды для `winws2` и `winws`. |
| [PT Root UI](https://www.paratype.com/fonts/pt/pt-root-ui) | **Paratype** | [SIL Open Font License 1.1](assets/fonts/OFL.txt). Шрифт интерфейса, зарезервированное имя PT Root UI. |
| [sing-box](https://github.com/SagerNet/sing-box) | **nekohasekai** и участники SagerNet | Встроенное ядро VPN, GPL-3.0-or-later. |
| [Xray-core](https://github.com/XTLS/Xray-core) | **Project X** и участники | Встроенное ядро XHTTP, MPL-2.0. |
| [ZXing.Net](https://github.com/micjahn/ZXing.Net) | **Michael Jahn** и участники ZXing | Чтение QR-кодов, Apache-2.0. |
| [YamlDotNet](https://github.com/aaubry/YamlDotNet) | **Antoine Aubry** и участники | Чтение YAML, MIT. |
| [Значки сервисов](licenses/SERVICE-ICONS.tsv) | Dashboard Icons, LobeHub, Simple Icons и владельцы сайтов | Apache-2.0, MIT, CC0 и условия соответствующих владельцев. Подробности в [уведомлениях](THIRD-PARTY-NOTICES.md). |
| [Flagpedia](https://flagpedia.net/download/icons) | **Flagpedia** | Флаги стран, public domain. |
| [NetZapret](https://github.com/RixyPow/netzapret) | RixyPow и участники | [MIT](licenses/NetZapret-MIT.txt) — списки доменов. |
| [domain-list-community](https://github.com/v2fly/domain-list-community) | V2Ray и участники V2Fly | [MIT](licenses/domain-list-community-LICENSE.txt) — данные каталога сервисов. |

</details>

[Встроенный набор](assets/bundle/NOTICE.md) · [Уведомления о компонентах](THIRD-PARTY-NOTICES.md) · [Исходники зависимостей](licenses/SOURCES.md) · [Сборка и тестирование](docs/DEVELOPMENT.md) · [Участие в разработке](CONTRIBUTING.md) · [Порядок выпуска](RELEASE.md)
