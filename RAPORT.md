## 1\. Întrebarea

**5** · La ce volum devine gRPC mai rapid decât REST + JSON? · măsura: timpul (ms) și octeții primiți

Datele: `carti_10000.csv` (10.000 de cărți), încărcate o singură dată în memoria serverului Biblioteca, ca să se măsoare doar transportul și serializarea, nu baza de date. Volume: 10, 100, 1.000 și 10.000 de cărți.

Configurațiile (diferă doar prin modul de transport):

* **C1** (referința): REST + JSON · `GET /api/catalog?count=N`
* **C2**: gRPC unar · `GetBooks`, toate cărțile într-un singur mesaj Protobuf
* **C3**: gRPC cu streaming de la server · `StreamBooks`, câte un mesaj Protobuf pentru fiecare carte

Măsurarea (Biblioteca.Agent, opțiunea 5): un apel de încălzire nemăsurat, apoi media a 20 de apeluri. Timpul include deserializarea la client. Octeți = lungimea răspunsului JSON (C1), respectiv mărimea mesajelor Protobuf + 5 octeți antetul gRPC al fiecărui mesaj (C2, C3). Server și client pe același calculator (localhost, HTTPS), build Debug.

## 2\. Rezultatele

Copiați aici cifrele afișate de program.

|Configurația|Rezultate (timp mediu · octeți)|
|-|-|
|C1|10: 0,94 ms · 1 858 · 100: 1,36 ms · 18 757 · 1.000: 9,09 ms · 188 579 · 10.000: 43,99 ms · 1 903 359|
|C2|10: 0,59 ms · 1 325 · 100: 1,15 ms · 13 402 · 1.000: 5,34 ms · 135 032 · 10.000: 26,55 ms · 1 368 781|
|C3|10: 0,60 ms · 1 345 · 100: 1,89 ms · 13 637 · 1.000: 8,66 ms · 137 367 · 10.000: 32,38 ms · 1 391 418|

Volum ales suplimentar (opțiunea 5, 5.000 de cărți): C1 26,33 ms · 950 862 · C2 20,18 ms · 683 546 · C3 39,09 ms · 694 884.

Comparație față de C1 (timpul REST împărțit la timpul gRPC; peste 1 = gRPC mai rapid):

|Volum|C1 / C2 (unar)|C1 / C3 (streaming)|Octeți C2 față de C1|
|-|-|-|-|
|10|1,59|1,57|−29%|
|100|1,18|0,72|−29%|
|1.000|1,70|1,05|−28%|
|10.000|1,66|1,36|−28%|

## 3\. Concluzia și implementarea

* Configurația aleasă: **C2 · gRPC unar** · de ce: este cea mai rapidă la toate cele 4 volume și trimite cu aproximativ 28–29% mai puțini octeți decât JSON (Protobuf este binar și nu repetă numele câmpurilor la fiecare carte). Răspunsul la întrebare: pe acest calculator, gRPC unar este mai rapid decât REST + JSON încă de la 10 cărți, dar la 10 și 100 de cărți diferența este sub 0,4 ms, adică neglijabilă, pentru că domină costul fix al unui apel. Diferența devine semnificativă **de la aproximativ 1.000 de cărți** (9,09 → 5,34 ms) și crește cu volumul (43,99 → 26,55 ms la 10.000). gRPC cu streaming (C3) este mai lent decât REST la 100 de cărți, aproape egal la 1.000 și mai rapid abia la 10.000; costul unui mesaj și al unei scrieri pentru fiecare carte îl face mereu mai lent decât varianta unară. Streamingul se justifică doar când clientul vrea să proceseze cărțile pe măsură ce sosesc sau când lista nu încape comod într-un singur mesaj.
* Unde este implementată în aplicație: opțiunea **5 (REST vs gRPC)** din clientul `Biblioteca.Agent`: utilizatorul alege volumul (sau Enter pentru toate cele 4 volume), iar programul afișează timpul și octeții pentru C1, C2 și C3. Fișierele:
  * `Biblioteca/Protos/catalog.proto`: contractul gRPC (`GetBooks` unar, `StreamBooks` streaming), înregistrat în `Biblioteca.csproj`
  * `Biblioteca/Services/CatalogGrpcService.cs`: încarcă `carti_10000.csv` și implementează serviciul gRPC
  * `Biblioteca/Program.cs`: endpoint-ul REST `GET /api/catalog?count=N` și `MapGrpcService<CatalogGrpcService>()`
  * `Biblioteca/Proiect_date/carti_10000.csv`: datele
  * `Biblioteca.Agent/Program.cs`: funcția `Masurare()` (opțiunea 5); `Biblioteca.Agent.csproj`: contractul `catalog.proto` ca client gRPC

## 4\. Folosirea AI

* Instrumente folosite: Claude (Anthropic)
* La ce pași: alegerea configurațiilor și a modului de măsurare, scrierea codului pentru serviciul gRPC, endpoint-ul REST și opțiunea 5 din client, redactarea raportului. Rularea măsurătorilor și verificarea rezultatelor le-am făcut eu.
