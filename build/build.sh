#!/usr/bin/env bash
# Compila e testa le librerie e la riga di comando su Linux/macOS (l'interfaccia WPF si compila solo su Windows).
set -euo pipefail
cd "$(dirname "$0")/.."
for p in src/TD.Migration.Cli tests/TD.Migration.Tests; do dotnet build "$p" -c Release; done
dotnet run --project tests/TD.Migration.Tests -c Release --no-build
