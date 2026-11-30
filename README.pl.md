# WorkTrace

**Lokalny rejestrator czasu pracy dla Windows, który rozlicza wątki prowadzone równolegle.**

English version: [README.md](README.md)

![Dzień pracy w panelu: godziny według tematów i oś czasu z wątkami na pierwszym planie i w tle](docs/images/dashboard-day.png)

Na zdalnym pulpicie jednego klienta trwa migracja, w przeglądarce odpowiadasz na zgłoszenie drugiego, a w
terminalu przewija się kompilacja dla trzeciego. Zwykły tracker policzy okno na wierzchu i zapomni o reszcie.
WorkTrace zapisuje, co jest otwarte i co ma fokus, dzieli każdą minutę między wątek, nad którym pracujesz, i te,
które czekają na Ciebie w tle, a z Twoich oznaczeń uczy się, które okno należy do którego klienta, projektu
i zadania. Nic nie opuszcza Twojego komputera.

## Co potrafi

- **Rozlicza pracę równoległą.** Wątek na pierwszym planie dostaje większość czasu (domyślnie 70%), wątki
  otwarte i niedawno dotknięte dzielą resztę, a temat, na który czekasz, można przypiąć. Raport pokaże też
  podział równy, pełny czas każdego wątku albo sam pierwszy plan: podział jest liczony z surowego zapisu, więc
  zmiana oznaczenia albo trybu przelicza także przeszłość.
- **Rozpoznaje, nad czym pracujesz**, a nie tylko w jakim programie: host sesji pulpitu zdalnego, `user@host`
  sesji PuTTY i SSH, katalog roboczy konsoli lub karty terminala, pełną ścieżkę dokumentu Excela, Worda
  i PowerPointa, foldery Eksploratora razem z udziałami sieciowymi, karty przeglądarki, a pomocniczo aktywny
  VPN i zmapowane udziały.
- **Uczy się lokalnie.** Z oznaczeń powstają reguły, a klasyfikator ML.NET trenowany na Twoich danych
  podpowiada resztę i sam przypisuje tylko to, czego jest pewny. Bez modelu językowego i bez chmury.
- **Obejmuje czas poza klawiaturą.** Stoper ręczny z zasobnika albo globalnym skrótem na lutowanie, montaż czy
  telefon, wpisy dodawane po fakcie, a po powrocie z przerwy jedno kliknięcie mówi, czym ta przerwa była.
- **Raportuje godziny według klienta, projektu i zadania**, dzień po dniu, z zaokrąglaniem i eksportem do CSV
  i XLSX.
- **Opcjonalnie odpowiada asystentowi AI** przez lokalny [serwer MCP](#asystent-ai-mcp), z osobnymi
  przełącznikami na to, co asystent może zobaczyć i zrobić.

| | |
|---|---|
| ![Raport tygodniowy według klienta, projektu i zadania](docs/images/dashboard-reports.png) | ![Karta z pytaniem, czym była przerwa](docs/images/gap-prompt.png) |

## Prywatność

WorkTrace patrzy na tytuły okien, czyli dokładnie na takie dane, które nie mogą nigdzie wypłynąć. Dlatego
prywatność to zbiór twardych zasad, a nie opcja:

- **Żadnych własnych połączeń wychodzących.** Panel słucha wyłącznie na `127.0.0.1`, za tokenem ważnym na czas
  jednego uruchomienia. Jedyne zapytanie, jakie aplikacja potrafi wysłać, to sprawdzenie aktualizacji, które
  uruchamiasz sam (Ustawienia → O programie): pyta GitHuba o numer najnowszego wydania i nie wysyła niczego
  o Tobie ani o Twoich danych. Wersja ze Sklepu tej funkcji nie ma.
- **Rzeczy prywatne nie są zapisywane w ogóle.** Okna przeglądarki w trybie prywatnym i wszystko, co pasuje do
  reguły prywatności, zostawia tylko czas w pozycji „(prywatne)”. Wbudowane listy obejmują bankowość, pocztę
  prywatną, media społecznościowe, zdrowie, randki, treści dla dorosłych i rozrywkę; widać je jako kategorie
  i każdą można wyłączyć.
- **Nieznane zostaje lokalnie i wygasa.** Karta przeglądarki albo okno, którego nikt nie sklasyfikował, czeka na
  Twoją decyzję, nie służy do nauki, nie trafia do eksportu i po 14 dniach traci treść.
- **Bez wierszy poleceń i bez haseł.** Z wiersza poleceń zostaje host, użytkownik i sesja, reszta jest
  odrzucana; hasła w tytułach i wierszach poleceń są wycinane, zanim cokolwiek zostanie zapisane.
- **Oznaczenie czegoś jako prywatne kasuje to wstecz**, także z plików bazy, a nie tylko z tabel.
- **W pliku dziennika nie ma tytułów, adresów, ścieżek ani hostów.**

Pełne zasady są w [docs/design.md](docs/design.md) (po angielsku).

![Reguły prywatności: własne reguły z nazwami, listy wbudowane jako kategorie](docs/images/privacy-rules.png)

## Instalacja

Wymagania: Windows 10 (wersja 2004) lub Windows 11, 64-bitowy. Paczki zawierają własne środowisko .NET.

- **Instalator** – `WorkTrace-Setup-<wersja>-x64.exe` ze strony
  [Releases](https://github.com/nieprzecietny/work-trace/releases). Instaluje dla bieżącego użytkownika i nie
  wymaga uprawnień administratora. Instalator nie jest jeszcze podpisany, więc Windows SmartScreen zapyta przed
  uruchomieniem.
- **Wersja przenośna** – rozpakuj `WorkTrace-<wersja>-win-x64-portable.zip` w dowolnym miejscu i uruchom
  `WorkTrace.App.exe`.
- **Microsoft Store** – paczkę MSIX buduje to repozytorium; wpis w Sklepie nie jest jeszcze opublikowany.

Uruchamiaj WorkTrace bez uprawnień administratora: proces z podwyższonymi uprawnieniami dostaje z Office tylko
tytuły dokumentów, bez ścieżek.

## Pierwsze kroki

1. Uruchom WorkTrace. Aplikacja siedzi w obszarze powiadomień; dwuklik na ikonie otwiera panel w przeglądarce.
2. W **Tematach** dodaj klientów, projekty i zadania.
3. Pracuj jak zwykle. W **Do oznaczenia** oznacz to, co zostało zapisane: przypisz do tematu, oznacz jako
   prywatne albo zignoruj. Po kilku oznaczeniach na temat zajrzyj do **Sugestii**: proponowane reguły
   i przypisania czekają na jedno kliknięcie.
4. **Dziś** pokazuje oś czasu dnia, **Luki** przerwy, których nikt nie rozliczył, a **Raporty** godziny.

Żeby się rozejrzeć bez zapisywania czegokolwiek, uruchom wersję z przykładowymi danymi:
`WorkTrace.App.exe --demo`.

## Asystent AI (MCP)

WorkTrace może udostępnić serwer [Model Context Protocol](https://modelcontextprotocol.io/), dzięki któremu
asystent taki jak Claude Code odpowie na pytanie „ile godzin poszło w zeszłym tygodniu na acme?” albo uruchomi
za Ciebie stoper. Serwer jest **domyślnie wyłączony**: wszystko, co zwróci narzędzie, staje się częścią rozmowy
asystenta i trafia do dostawcy modelu. Poziom dostępu wybierasz w **Ustawienia → Asystent AI (MCP)**:

| Przełącznik | Narzędzia | Co dostaje asystent |
|---|---|---|
| Serwer MCP | `get_status`, `list_topics`, `get_time_report`, `get_day_timeline`, `list_gaps`, `list_manual_entries` | tematy, godziny, odcinki dnia, nierozliczone przerwy |
| Szczegóły | `get_topic_activity` | nazwy służbowych okien, hostów, dokumentów i folderów przypisanych do tematu; notatki wpisów ręcznych |
| Akcje | `start_timer`, `stop_timer`, `add_manual_entry`, `assign_gap`, `pin_topic`, `unpin_topic` | stoper ręczny, nowe wpisy, przypisywanie przerw; nic nie jest zmieniane ani usuwane |

Niezależnie od przełączników czas prywatny i ignorowany nie jest raportowany w ogóle, niesklasyfikowane okna
nigdy nie są wymieniane z nazwy, a reguły nie są udostępniane. Każde zapytanie asystenta widać na stronie
ustawień.

Strona ustawień pokazuje gotowe polecenie dla Claude Code z wpisanym kluczem:

```
claude mcp add --transport http --scope user worktrace http://127.0.0.1:<port>/mcp --header "Authorization: Bearer <klucz>"
```

Serwer odpowiada tylko wtedy, gdy WorkTrace działa.

![Karta MCP w ustawieniach: trzy przełączniki, polecenie podłączenia i lista zapytań](docs/images/settings-mcp.png)

## Budowanie ze źródeł

Potrzebny jest .NET SDK 10 na Windows.

```
dotnet build WorkTrace.sln -v q --nologo
dotnet test WorkTrace.sln --nologo --filter "Category!=Live"
dotnet run --project src/WorkTrace.App -- --demo
```

Paczki:

```
powershell -ExecutionPolicy Bypass -File packaging/build-installer.ps1
powershell -ExecutionPolicy Bypass -File packaging/build-msix.ps1
```

[docs/packaging.md](docs/packaging.md) opisuje instalator, paczkę do Sklepu i automatyczne wydania,
[docs/design.md](docs/design.md) to specyfikacja, a [CONTRIBUTING.md](CONTRIBUTING.md) zawiera zasady pracy nad
kodem (wszystkie po angielsku).

## Stan projektu

Wersja 0.1.0, wczesne wydanie zbudowane i sprawdzone na jednej stacji roboczej z Windows 11.

- Sprawdzone przeglądarki to Chrome i Edge; Firefox, Brave, Vivaldi i Opera korzystają z tego samego kodu, ale
  nie były weryfikowane.
- Tytuły pulpitu zdalnego i Office są rozpoznawane dla angielskiego i polskiego Windows; polskie brzmienie nie
  było jeszcze sprawdzone na prawdziwym systemie.
- Paczka do Sklepu i instalator budują się i przechodzą walidację, ale nie przeszły jeszcze certyfikacji
  Sklepu.
- Adres karty przeglądarki da się odczytać tylko wtedy, gdy karta jest aktywna; karta, która nigdy nie była na
  wierzchu, nie jest zapisywana.
- PowerShell nie zmienia katalogu procesu przy `cd`; strona ustawień pokazuje jednolinijkowy wpis do profilu,
  który umieszcza katalog w tytule karty.

## Licencja

WorkTrace jest wolnym oprogramowaniem na licencji
[GNU Affero General Public License w wersji 3](LICENSE) (AGPL-3.0).

W skrócie: każdy, także firma, może go używać, czytać, zmieniać i przekazywać dalej za darmo. Jeśli
przekazujesz zmienioną wersję innym albo udostępniasz ją innym przez sieć, musisz dać im jej kod źródłowy na
tej samej licencji.

Jeśli używasz WorkTrace do rozliczania pracy zarobkowej, jest licencja komercyjna za 10 USD za stanowisko
rocznie, darmowa, gdy rozliczana praca to open source, opłacana przez
[GitHub Sponsors](https://github.com/sponsors/nieprzecietny). AGPL nie zobowiązuje do jej kupna; to uczciwy
sposób zapłaty za narzędzie oraz rozwiązanie dla organizacji, które nie mogą używać oprogramowania na AGPL.
Zamknięte produkty zbudowane na WorkTrace wymagają osobnej umowy. Szczegóły: [COMMERCIAL.md](COMMERCIAL.md).

To streszczenie nie jest poradą prawną; wiążący jest tekst licencji. Komponenty innych autorów i ich licencje
są wymienione w pliku [NOTICE](NOTICE).
