# Componenti di terze parti

## Inventario dipendenze
| Componente | Versione | Licenza | Uso |
|---|---|---|---|
| .NET Runtime e Windows Desktop Runtime (incluso nell'eseguibile self-contained) | 10.0 | MIT | Runtime dell'applicazione |

Nessun pacchetto NuGet di terze parti è referenziato dal progetto (vedi `docs/adr/DECISIONI.md`, ADR-003).

## Strumenti usati solo in fase di build
- .NET SDK (MIT), GitHub Actions `actions/checkout`, `actions/setup-dotnet`, `actions/upload-artifact`, `actions/download-artifact` (MIT).

## Risorse grafiche
Logo, simbolo e icona: marchio di Tecnico Digitale (file sorgente in `assets/brand/`), di proprietà del titolare. Icone dell'interfaccia: font di sistema Segoe Fluent Icons / Segoe MDL2 Assets di Windows (non redistribuiti).

## Testo della licenza MIT (.NET)
Copyright (c) .NET Foundation and Contributors. Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the "Software"), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions: The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software. THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
