# Basis threat model van de starter app

Dit is het vertrekpunt voor wie opdracht 1 niet heeft. Het beschrijft de starter app zoals ze was: zonder pipeline, zonder WAF, zonder inloggen. De kolom Status toont hoe het er na opdracht 4 voor staat. Ons volledige threat model (T1 tot T36) en de huidige architectuur staan in onze verslagen.

## Architectuur van de starter app

```mermaid
flowchart LR
  subgraph Internet
    U([Gebruiker<br/>browser met de SPA])
    D([Developer<br/>laptop])
    GH[(GitHub<br/>repository)]
  end
  subgraph Server["Server (Linux, Docker)"]
    subgraph Docker["Docker netwerk"]
      A((App<br/>statische SPA en API))
      DB[(PostgreSQL)]
    end
  end
  U -- "1. HTTP, poort 8080<br/>SPA laden, geen authenticatie" --> A
  U -- "2. HTTP, poort 8080, JSON naar /api<br/>naam in de header X-User" --> A
  A -- "3. SQL over TCP, poort 5432<br/>wachtwoord" --> DB
  D -- "4. SSH, poort 22<br/>rootwachtwoord" --> Server
  D -- "5. HTTPS<br/>GitHub account" --> GH
  Server -- "6. HTTPS<br/>publieke repo, geen authenticatie" --> GH
```

Vertrouwensgrenzen: tussen de browser en de server, tussen het internet en de server, en tussen de server en het Docker netwerk. Let op: de SPA draait in de browser van de gebruiker. Alles wat de SPA controleert, kan een aanvaller omzeilen. Enkel wat de API controleert, telt.

## Dreigingen

Formulering: een A doet B op C door D, wat leidt tot E.

| # | STRIDE | Dreiging | Maatregel | Opdracht | Status |
|---|---|---|---|---|---|
| 1 | Spoofing | Een gebruiker zet de naam van iemand anders in de header X-User, door het ontbreken van authenticatie, wat leidt tot het lezen van andermans berichten | Inloggen via een identity provider, tokens die de API valideert | 4 | Opgelost in opdracht 4: inloggen via Keycloak, de API controleert het access token en haalt de gebruiker eruit. `X-User` bestaat niet meer. |
| 2 | Information disclosure | Een aanvaller luistert het verkeer af op flow 1 en 2, door het gebruik van HTTP, wat leidt tot het lekken van berichten | HTTPS | 2 | Opgelost in opdracht 2: HTTPS via BunkerWeb, met een certificaat van Let's Encrypt. |
| 3 | Information disclosure | Een beheerder of aanvaller met toegang tot de databank leest alle berichten, doordat ze onversleuteld bewaard worden, wat leidt tot verlies van vertrouwelijkheid | End to end encryptie | 3 | Opgelost in opdracht 3 voor de inhoud: versleuteling (OTP mod 37) en HMAC-SHA256 in de browser. Metadata (wie, naar wie, wanneer) blijft leesbaar. |
| 4 | Elevation of privilege | Een gebruiker vraagt een bericht op met het id van iemand anders, door het ontbreken van autorisatie, wat leidt tot het lezen of verwijderen van andermans berichten | Autorisatie per bericht | 5 | Opgelost in opdracht 4: OpenFGA beslist per bericht. Enkel de ontvanger leest het, enkel de afzender verwijdert het. |
| 5 | Information disclosure | Iemand met toegang tot de repository leest het databankwachtwoord, doordat het in de configuratie staat, wat leidt tot volledige toegang tot de databank | Geheimen in een secrets manager | 6 | Deels in opdracht 2: de geheimen staan in GitHub Secrets en komen bij de uitrol in `.env`, niet in git. Een secrets manager volgt in opdracht 6. |
| 6 | Tampering | Een aanvaller stuurt kwaadaardige invoer via een invoerveld, door onvoldoende validatie of encoding, wat leidt tot het uitvoeren van code of queries | Secure coding, SAST en een WAF | 2 | Opdracht 2: CodeQL in de pipeline en de WAF van BunkerWeb. De SQL-injectie en de XSS van de starter app zijn opgelost in opdracht 3. |
| 7 | Tampering | Een aanvaller verstopt kwaadaardige code in een bibliotheek die de app gebruikt, door het ontbreken van controle op afhankelijkheden, wat leidt tot overname van de app | SCA in de pipeline | 2 | Opgelost in opdracht 2: Trivy en Retire.js in de pipeline. |
| 8 | Spoofing | Een aanvaller raadt het rootwachtwoord van de server via flow 4, door aanmelden met wachtwoord, wat leidt tot overname van de server | SSH sleutels, fail2ban | 2 | Opdracht 2: aanmelden op de VM gebeurt met een SSH-sleutel, niet met een wachtwoord. |
| 9 | Denial of service | Een aanvaller overspoelt de app met requests, door het ontbreken van rate limiting, wat leidt tot onbeschikbaarheid | Rate limiting in de WAF | 2 | Opdracht 2: rate limiting en bad behavior in BunkerWeb. Sinds opdracht 4 een aparte limiet voor de login (`/auth/`). |
| 10 | Repudiation | Een gebruiker ontkent dat hij een bericht stuurde, doordat de afzender niet bewezen wordt en er geen logging is, wat leidt tot discussie zonder bewijs | Authenticatie, handtekeningen en logging | 3 en 4 | Deels in opdracht 4: de afzender komt uit het token, niet meer uit wat de gebruiker invult. Geen handtekening per gebruiker en geen aparte logging. |
