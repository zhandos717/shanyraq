<p align="center"><img src="assets/logo-128.png" width="96" alt="Shanyraq"></p>

<h1 align="center">Shanyraq</h1>

<p align="center">
  <a href="https://github.com/zhandos717/shanyraq/releases/latest/download/Shanyraq.Teacher.exe"><img src="https://img.shields.io/badge/%D0%9C%D2%B1%D2%93%D0%B0%D0%BB%D1%96%D0%BC%D0%B3%D0%B5-%D0%B6%D2%AF%D0%BA%D1%82%D0%B5%D1%83-C9A15B?style=for-the-badge&logo=windows&logoColor=white" alt="Мұғалімге жүктеу"></a>
  <a href="https://github.com/zhandos717/shanyraq/releases/latest/download/Shanyraq.Agent.exe"><img src="https://img.shields.io/badge/%D0%9E%D2%9B%D1%83%D1%88%D1%8B%D2%93%D0%B0-%D0%B6%D2%AF%D0%BA%D1%82%D0%B5%D1%83-6F7F3E?style=for-the-badge&logo=windows&logoColor=white" alt="Оқушыға жүктеу"></a>
</p>

<p align="center">
  <a href="https://github.com/zhandos717/shanyraq/actions/workflows/build.yml"><img src="https://github.com/zhandos717/shanyraq/actions/workflows/build.yml/badge.svg" alt="build"></a>
  <a href="https://github.com/zhandos717/shanyraq/releases/latest"><img src="https://img.shields.io/github/v/release/zhandos717/shanyraq?label=%D0%BD%D2%B1%D1%81%D2%9B%D0%B0" alt="нұсқа"></a>
  <a href="LICENSE.md"><img src="https://img.shields.io/badge/license-PolyForm%20Noncommercial-6F675C" alt="license"></a>
</p>

<p align="center">Windows 10/11 x64 · .NET орнатудың қажеті жоқ · <a href="https://github.com/zhandos717/shanyraq/releases">барлық нұсқалар</a></p>

Shanyraq (шаңырақ — барлығы астына жиналатын киіз үйдің төбесі) — бір жергілікті желідегі
(LAN немесе Wi-Fi) мектеп компьютер сыныбына арналған бағдарлама. Мұғалім әр оқушы компьютерін
тірі суретімен көріп отырады және:

- файл жібере алады (батырмамен немесе терезеге сүйреп тастап); файлдар `Жұмыс үстелі\Мұғалімнен келген файлдар` папкасына түседі
- бір экранды немесе барлық экранды бірден көре алады (жылдамдық/сапа таңдауы, кадр жиілігі және трафик көрсетіледі)
- компьютерді қашықтан басқара алады (тінтуір, пернетақта, Unicode мәтін)
- компьютердегі ашық бағдарламаларды көріп, жаба алады және тыйым тізіміне қоса алады
- «тұрақты бақылауды» қоса алады: оқушы агенті тыйым салынған бағдарламаларды әр 5 секунд сайын жабады
- оқушылардың экранына шығатын хабарлама жібере алады
- әр компьютермен жеке хат алмаса алады: оқушы трей жанындағы шағын терезеден жауап береді
- компьютерлерді құлыптай, өшіре, қайта қоса және Wake-on-LAN арқылы қоса алады

Интерфейс қазақ тілінде. Оқушы компьютерлеріне агенттен басқа ешнәрсе орнатудың қажеті жоқ.

![Мұғалімнің негізгі терезесі](docs/screenshots/teacher-main.png)

| Барлық экран | Ашық бағдарламалар | Оқушы агентін орнату |
|---|---|---|
| ![](docs/screenshots/teacher-screens.png) | ![](docs/screenshots/teacher-processes.png) | ![](docs/screenshots/agent-setup.png) |

## Қолдану

1. Әр оқушы компьютерінде `Shanyraq.Agent.exe` бағдарламасын бір рет іске қосыңыз. Кабинет нөмірін,
   компьютер нөмірін және кабинет паролін енгізіңіз. Агент трейде жұмыс істейді және Windows-пен бірге
   іске қосылады (`HKCU\…\Run\Shanyraq`). Трей мәзірі (баптаулар, шығу) кабинет паролін сұрайды.
2. Мұғалім компьютерінде `Shanyraq.Teacher.exe` іске қосып, сол кабинет пен парольді енгізіңіз.
   Оқушылар бірнеше секундта пайда болады.
3. Қаласаңыз, Wake-on-LAN үшін: әр оқушы компьютерінде `wol_setup.bat` файлын әкімші атынан іске қосыңыз
   (magic packet арқылы оянуды қосады және жылдам іске қосуды өшіреді), BIOS-та Wake-on-LAN қосыңыз.
   Мұғалім MAC мекенжайын білуі үшін компьютер кемінде бір рет желіде көрінуі керек.

Талаптар: Windows 10/11 x64, барлық компьютер бір ішкі желіде, сағаттары бір минуттан артық
айырмашылықсыз (сұраныстар кабинет паролі мен уақыт белгісімен қол қойылады). Порттар: оқушы
компьютерлерінің брандмауэрінде UDP 50506 (іздеу) және TCP 50505 (командалар) ашық болуы керек;
мұғалім компьютеріндегі TCP 50507 хат жауаптарын лезде жеткізеді (міндетті емес, «Хат алмасу» бөлімін қараңыз).

Баптаулар `%USERPROFILE%\.shanyraq.json` файлында сақталады. Алғаш іске қосқанда алдыңғы нұсқаның
`.synyp_zhelisi.json` файлы бар болса, баптаулар содан көшіріледі. Желі хаттамасы өзгерген жоқ,
сондықтан ескі және жаңа нұсқалар бір-бірімен жұмыс істей береді.

## Хат алмасу

Әр оқушы карточкасында хат батырмасы бар (оқылмаған хаттар саны көрсетіледі). Ол сол компьютермен
хат алмасу терезесін ашады: уақыты көрсетілген тарих, мәтін өрісі; Enter — жіберу, Shift+Enter — жаңа жол.
Бірнеше хат терезесін бірге ашуға болады. «Хабарлама» батырмасы бұрынғыдай бірнеше компьютерге
бір жақты хабар жібереді. Тарих әр кабинет пен компьютер бойынша `%APPDATA%\Shanyraq\chat` папкасында
сақталады (әр компьютерге соңғы 200 жол).

Оқушы компьютерінде мұғалімнің хаты трей үстіндегі шағын терезеде ашылады (пернетақта фокусын
алмайды); оқушы сонда жауап береді. Трейдегі «Мұғалімге жазу» мәзірі хат алмасуды бастайды, егер мұғалім
рұқсат етсе: Баптаулар → «Оқушыларға жазуға рұқсат» (әдепкіде қосулы). Бұл нұсқаға дейінгі агенттер
хатты қалқымалы хабар ретінде алады, ал хат терезесінде олардың жауап бере алмайтыны жазылады.
Жауаптар мұғалім компьютерінің TCP 50507 портына келеді; брандмауэр бұл портты жапса, жауаптар бірнеше
секундта оқушы порты арқылы жиналады. Мұғалім алғанын растамайынша, оқушы жауапты өшірмейді, сондықтан
желі үзілсе де хат жоғалмайды (толығырақ: [docs/PROTOCOL.md](docs/PROTOCOL.md#3a-chat-two-way-per-pc)).

| Мұғалім | Оқушы |
|---|---|
| ![](docs/screenshots/chat-teacher.png) | ![](docs/screenshots/chat-student.png) |

## Тақырыптар

Баптаулар → ТАҚЫРЫП. Үлгіні бассаңыз, бірден көрсетеді; «Сақтау» оны сақтайды (`~/.shanyraq.json`
файлында `"theme"` ретінде), «Бас тарту» алдыңғысын қайтарады.

| | |
|---|---|
| **Шаңырақ** (әдепкі): жылы графит, жез | **Киіз**: ашық киіз, терракота |
| ![](docs/screenshots/theme-shanyraq.png) | ![](docs/screenshots/theme-kiiz.png) |
| **Түн**: қою тақтатас, күңгірт көгілдір | **Дала**: ашық дала, зәйтүн |
| ![](docs/screenshots/theme-tun.png) | ![](docs/screenshots/theme-dala.png) |

**Жүйе** Windows-тың ашық/қою баптауына ілеседі (Шаңырақ / Киіз) және ол өзгергенде ауысады.
Оқушы агенті әрдайым жүйе баптауына ілеседі. Әр палитра (`src/Shanyraq.Teacher/Themes/*.xaml`)
бірдей кілттерді анықтайды, мәтін түстері WCAG AA контраст талабына сай. `--theme <id>` бір рет іске
қосуға сақталған тақырыпты ауыстырады.

## Жинау

Windows-та .NET SDK 9:

```powershell
dotnet build Shanyraq.sln -c Release
dotnet test  Shanyraq.sln -c Release
# .\publish папкасына тәуелсіз бір файлды exe
dotnet publish src/Shanyraq.Teacher -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o publish
dotnet publish src/Shanyraq.Agent   -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o publish
```

Пайдалы кілттер:

| бағдарлама | кілт | әсері |
|---|---|---|
| Мұғалім | `--demo` | жалған сынып, желісіз, ешнәрсе сақталмайды |
| Мұғалім | `--screenshot file.png [--view main\|wall\|procs\|chat]` | терезені PNG-ге салып, шығады (жоғарыдағы суреттер осылай алынған) |
| Мұғалім, Агент | `--config file.json` | басқа баптау файлын қолдану |
| Агент | `--no-autostart` | `Run` тізілім кілтін өзгертпейді |
| Агент | `--save-dir dir` | келген файлдар сақталатын папка |
| Агент | `--quiet` | қалқымалы терезесіз, Explorer-сіз, қуат командалары орындалмайды (тест үшін) |
| Агент | `--screenshot file.png` | орнату терезесін PNG-ге салып, шығады |
| Агент | `--screenshot-chat file.png` | үлгі хаттары бар хат терезесін PNG-ге салып, шығады |
| Агент | `--tcp-port n`, `--udp-port n` | басқа порттар (тест үшін; мұғалім тек әдепкі порттарға қосылады) |
| Агент | `--echo-chat` | мұғалімнің әр хатына `echo: …` деп жауап береді (тест үшін) |

## Құрылымы

```
Shanyraq.sln
├─ src/Shanyraq.Core          UI-сыз кітапхана
│    Wire.cs            тұрақтылар, HMAC-SHA256 қолтаңба/тексеру, JSON оқу
│    Framing.cs         жол соңымен аяқталатын JSON тақырып + деректер
│    TeacherClient.cs   UDP іздеу және барлық TCP командалар (файл, экран, процестер, жабу, саясат, хабар, хат, енгізу, қуат)
│    Chat.cs            хаттар, мұғалім жағындағы жауап тыңдаушысы, әр компьютердің JSON-lines тарихы
│    StudentServer.cs   UDP жауап беруші + асинхронды TCP сервер; әрекеттер IStudentHost арқылы
│    Config.cs          ортақ JSON баптаулар (белгісіз кілттерді сақтайды, алдыңғы файлдан көшіреді)
│    Models.cs          ортақ жазбалар, UI таңдаулары, қорғалған процестер, IP/MAC, Wake-on-LAN
├─ src/Shanyraq.Agent         WinForms трей бағдарламасы (оқушы)
│    ScreenCapture.cs   DXGI Desktop Duplication (Vortice), GDI қосалқы жолы, қайта қолданылатын суреттер,
│                       экран өзгермесе — кэштегі JPEG
│    InputInjector.cs   SendInput: тінтуір, дөңгелек, пернелер, Unicode таңбалар
│    AgentHost.cs       IStudentHost: процестер, жабу, тыйым тізімі, хабарлар, қуат
│    Ui.cs, Program.cs  орнату терезесі, хабарлама, «мұғалім басқарып отыр» белгісі, трей, автоіске қосу
├─ src/Shanyraq.Teacher       WPF бағдарламасы (мұғалім), тақырыптары Theme.xaml мен Themes/ ішінде
│    Classroom.cs       іздеу циклі, суреттер, мақсаттар, демо режимі
│    MainWindow         оқушы карточкалары мен әрекеттер
│    ScreenWindow       бір экранды көру және қашықтан басқару
│    WallWindow         барлық экран торы
│    ProcessesWindow    ашық бағдарламалар, жабу, тыйым салу
├─ tests/Shanyraq.Core.Tests  xUnit: қолтаңба үлгілері, фрейминг, баптаулар, клиент ↔ сервер
├─ assets/                    logo.svg, PNG, shanyraq.ico (tools/render_logo.py салады)
└─ docs/PROTOCOL.md           желі хаттамасының толық сипаттамасы
```

Бәрі асинхронды: желі сұраныстарының ешқайсысы UI ағынында орындалмайды.

## Лицензия

[PolyForm Noncommercial 1.0.0](LICENSE.md). Бағдарламаны мектептерде, оқу орындарында, жеке және
коммерциялық емес мақсатта тегін қолдануға, өзгертуге және таратуға болады. Коммерциялық қолдану
(сату, ақылы қызметке қосу т.б.) үшін авторға жазыңыз.
