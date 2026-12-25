#!/usr/bin/env bash
# Consumer smoke test of the template (docs/plan/PLAN.md F5.2). Packs the NovaCore packages and the template into a local
# feed, creates a project from the template with each identity option, each database and multi-tenancy off and on
# (--auth x --db x --multitenancy), and builds and tests it the way a consumer does: the packages come from the feed (not
# from this repository's projects), warnings are errors, the package licenses pass the project's gate and the migrations
# match the model.
# Usage: eng/template-smoke.sh [work-directory]
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
if [[ -n "${1:-}" ]]; then
  work="$1"
else
  work="$(mktemp -d)"
  trap 'rm -rf "$work"' EXIT
fi
rm -rf "$work/feed" "$work/hive" "$work/packages" "$work/cli-home" "$work/projects"
mkdir -p "$work/cli-home" "$work/projects"

# dotnet on Windows (Git Bash) wants Windows paths in options and environment variables.
native() { if command -v cygpath > /dev/null; then cygpath -w "$1"; else printf '%s' "$1"; fi; }

feed="$(native "$work/feed")"
hive="$(native "$work/hive")"
# A package cache of its own: the packed packages reuse one version, and a shared cache would keep a stale copy.
export NUGET_PACKAGES="$(native "$work/packages")"
# A CLI home of its own too: "dotnet tool restore" records each tool's path in the CLI home. A path into this run's
# package cache would outlive the run there, every later "dotnet ef" would fail, and a restore doesn't repair the record.
export DOTNET_CLI_HOME="$(native "$work/cli-home")"
export DOTNET_GENERATE_ASPNET_CERTIFICATE=false DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=false

echo "== Packing into $feed"
dotnet pack "$root/NovaCore.slnx" -c Release -o "$feed" --version-suffix smoke

template="$(ls "$work"/feed/BMD.NovaCore.Templates.*.nupkg)"
echo "== Installing $(basename "$template") into a template hive of its own"
dotnet new install "$(native "$template")" --debug:custom-hive "$hive"

for auth in BuiltIn External; do
for db in SqlServer PostgreSql; do
for mt in false true; do
  # Short names: on Windows a native library's path under tests/<name>.Api.Tests/bin must stay within MAX_PATH.
  case "$db" in SqlServer) name="Smoke${auth}Sql" ;; PostgreSql) name="Smoke${auth}Pg" ;; esac
  if [[ "$mt" == true ]]; then name="${name}Mt"; fi
  project="$work/projects/$name"
  echo "== dotnet new novacore --auth $auth --db $db --multitenancy $mt"
  dotnet new novacore -n "$name" --auth "$auth" --db "$db" --multitenancy "$mt" -o "$(native "$project")" \
    --debug:custom-hive "$hive"

  # The generated nuget.config sends every package to nuget.org; here BMD.NovaCore.* come from the local feed instead
  # (the more specific pattern wins), so the packages just packed are the ones tested.
  (
    cd "$project"
    dotnet nuget add source "$feed" --name smoke --configfile nuget.config
    sed -i 's|</packageSourceMapping>|  <packageSource key="smoke"><package pattern="BMD.NovaCore.*" /></packageSource>\n  </packageSourceMapping>|' nuget.config
    grep -q '<packageSource key="smoke">' nuget.config || { echo "::error::$name: nuget.config has no mapping for the local feed"; exit 1; }
  )

  echo "== $name: build, test, package licenses"
  (cd "$project" && dotnet build -c Release && dotnet test -c Release --no-build && bash eng/check-licenses.sh)

  echo "== $name: migrations match the model"
  (
    cd "$project"
    dotnet tool restore
    api="src/Api/$name.Api"
    dotnet ef migrations has-pending-model-changes --project "$api" --startup-project "$api" \
      --context TodosDbContext --configuration Release --no-build
    if [[ "$auth" == BuiltIn ]]; then
      dotnet ef migrations has-pending-model-changes --project "$api" --startup-project "$api" \
        --context IdentityServerDbContext --configuration Release --no-build
    fi
    if [[ "$mt" == true ]]; then
      dotnet ef migrations has-pending-model-changes --project "$api" --startup-project "$api" \
        --context MultiTenancyDbContext --configuration Release --no-build
    fi
  )

  echo "== $name: nothing of this repository's own"
  for path in docs .claude .template.config PACKAGE.md .github/workflows/release.yml; do
    if [[ -e "$project/$path" ]]; then echo "::error::$name contains $path"; exit 1; fi
  done
  if find "$project" -name 'PublicAPI.*.txt' -not -path '*/bin/*' -not -path '*/obj/*' | grep -q .; then
    echo "::error::$name contains PublicAPI files"; exit 1
  fi
  if grep -rIl --exclude-dir=bin --exclude-dir=obj -e 'Muhammed' -e 'NOVACORE_PACKAGE_VERSION' -e 'NOVACORE_HTTPS_PORT' -e 'NOVACORE_HTTP_PORT' -e 'MyService' -e '#if (' "$project"; then
    echo "::error::$name contains the author's name or an unreplaced template token or conditional (files above)"; exit 1
  fi

  echo "== $name: the chosen database only"
  # One migration set per context, the chosen provider's, in Migrations (the template keeps the others apart).
  if find "$project" \( -path '*MigrationsPostgreSql*' -o -path '*TenantMigrations*' \) -not -path '*/bin/*' -not -path '*/obj/*' \
    | grep -q .; then
    echo "::error::$name contains a MigrationsPostgreSql or *TenantMigrations folder"; exit 1
  fi
  if [[ "$db" == SqlServer ]]; then use=UseSqlServer; annotations=SqlServer; other=Npgsql; else use=UseNpgsql; annotations=Npgsql; other=SqlServer; fi
  grep -q "$use" "$project/src/Api/$name.Api/Program.cs" || { echo "::error::$name doesn't call $use"; exit 1; }
  grep -q "$annotations" "$project/src/Api/$name.Api/Todos/Migrations/TodosDbContextModelSnapshot.cs" \
    || { echo "::error::$name's Todos migrations aren't $db's"; exit 1; }
  if grep -rIl --exclude-dir=bin --exclude-dir=obj -e "$other" "$project/src"; then
    echo "::error::$name references the other database (files above)"; exit 1
  fi

  echo "== $name: multi-tenancy $mt"
  snapshot="$project/src/Api/$name.Api/Todos/Migrations/TodosDbContextModelSnapshot.cs"
  if [[ "$mt" == true ]]; then
    grep -q AddCoreMultiTenancy "$project/src/Api/$name.Api/Program.cs" \
      || { echo "::error::$name doesn't call AddCoreMultiTenancy"; exit 1; }
    grep -q 'HasIndex("TenantId", "Title")' "$snapshot" || { echo "::error::$name's todos aren't tenant entities"; exit 1; }
  else
    # The outbox has a TenantId column either way; a tenant entity and the add-on come with --multitenancy only.
    if grep -rIl --exclude-dir=bin --exclude-dir=obj -e MultiTenancy -e ITenantEntity "$project/src" "$project/tests"; then
      echo "::error::$name has multi-tenancy without --multitenancy (files above)"; exit 1
    fi
  fi
done
done
done

echo "== Template smoke test passed"
