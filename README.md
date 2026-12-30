# NovaCore — .NET 10 Tek-Geliştirici Modüler Monolit Çekirdeği

Tek geliştirici + Web API + minimum karmaşıklık için tasarlanmış, **derleme-zamanı modüler monolit**
mimarisi. İnce bir paylaşılan **BuildingBlocks çekirdeği** + her modülde **Vertical Slice (dikey dilim)**
ile organize edilmiş iş modülleri.

> **Lisans felsefesi:** MediatR ve AutoMapper artık ticari (Lucky Penny). NovaCore bunları **kullanmaz**.
> Yerine: sade CQRS (mediator yok), **Mapperly** (Apache-2.0), .NET 10'un yerleşik validation'ı,
> **Scalar** (MIT) ve Microsoft-yerleşik bileşenler. Çekirdek paketler yalnızca Microsoft paketlerine bağlıdır;
> üçüncü taraf kütüphaneler (Serilog, OpenTelemetry, Scalar) opsiyonel eklenti paketlerindedir. Hepsi MIT/Apache.

---

## İçindekiler
- [Yeni Proje (Tüketici Rehberi)](#yeni-proje-tüketici-rehberi)
  - [Kurulum](#kurulum) · [Şablon ne üretir](#şablon-ne-üretir) · [Sorumluluk modeli](#sorumluluk-modeli) ·
    [Kontrol listesi](#yeni-proje-kontrol-listesi) · [Ayarları ezmek](#ayarları-ezmek) ·
    [Nesne düzeyi yetki](#nesne-düzeyi-yetki) · [Çok kiracılılık](#çok-kiracılılık) · [BFF](#tarayıcı-uygulamaları-bff) ·
    [Migration dağıtımı](#migrationların-dağıtımı) · [Güncelleme](#güncelleme)
- [Bu Repoda Çalışmak](#bu-repoda-çalışmak)
- [Mimari](#mimari)
- [Proje Ağacı](#proje-ağacı)
- [Yeni Modül Ekleme](#yeni-modül-ekleme)
- [Modüller Arası İletişim](#modüller-arası-i̇letişim)
- [Cross-Cutting Concern'ler](#cross-cutting-concernler)
- [Güvenlik & Yetkilendirme](#güvenlik--yetkilendirme)
- [Konfigürasyon](#konfigürasyon)
- [Veritabanı & Migration](#veritabanı--migration)
- [Test](#test)
- [Çekirdeği Dağıtma (Template / NuGet)](#çekirdeği-dağıtma)
- [Paket / Lisans Tablosu](#paket--lisans-tablosu)
- [Kararı Değiştirecek Eşikler](#kararı-değiştirecek-eşikler)

---

## Yeni Proje (Tüketici Rehberi)

NovaCore bir projeye iki parça hâlinde gelir: **paketler** (`BMD.NovaCore.*`, nuget.org, token'sız) ve onlara bağlı bir
iskelet üreten **şablon** (`BMD.NovaCore.Templates`). Paketler NovaCore'un sorumluluğundadır ve sürümle güncellenir.
Şablonun ürettiği kod ilk andan itibaren projenindir.

### Kurulum

```bash
# 1) Şablon paketi (nuget.org, token'sız)
dotnet new install BMD.NovaCore.Templates::0.4.0

# 2) Proje
dotnet new novacore -n SiparisServisi                    # kimlik sağlayıcı host'un içinde (--auth BuiltIn), SQL Server (--db SqlServer)
dotnet new novacore -n SiparisServisi --auth External    # harici sağlayıcı (Entra ID, Keycloak): yalnızca token doğrulanır
dotnet new novacore -n SiparisServisi --db PostgreSql    # PostgreSQL
dotnet new novacore -n SiparisServisi --multitenancy     # birçok kuruma satılan ürün: kurumlar, üyelik, kurum kapsamlı Todos
cd SiparisServisi && dotnet build && dotnet test         # veritabanı sunucusu gerekmez: testler SQLite kullanır
```

- nuget.org'daki ilk şablon 0.3.0'dır. 0.2.0 ve öncesinin şablonu yalnız GitHub Packages'tadır ve bir token ister
  (DECISIONS D-050, D-108); 0.2.1 ayrı yayımlanmadı, değişiklikleri 0.3.0'dadır. 0.3.1 de yayımlanmadı; içeriği 0.4.0'dadır.
- **Var olan projeyi yükseltmek:** sürümün [docs/upgrades](docs/upgrades/0.4.0.md) rehberi: adımlar, projede aranacak davranış
  değişiklikleri ve isteğe bağlı sadeleştirme.
- **Paket ID'leri `BMD.NovaCore.*`, içlerindeki assembly ve namespace'ler `NovaCore.*`'dır** (`BMD.NovaCore.AspNetCore` →
  `using NovaCore.AspNetCore;`). nuget.org'da başka sahiplerin `NovaCore.*` paketleri var; üretilen `nuget.config`
  her paketi yalnızca nuget.org'dan alır. Sonradan eklenen bir kaynak kendi `packageSourceMapping` kaydını ister.
- `--auth BuiltIn`: `NovaCore.Identity.OpenIddict` host'ta çalışır, Development'ta `Jwt:Authority` host'un kendisidir
  (https profili). Scalar (`/scalar/v1`) Authorization Code + PKCE ile giriş yapar.
- `--auth External`: kimlik sağlayıcı yoktur. `Jwt:Authority`'ye sağlayıcının issuer adresini yazın ve o sağlayıcının
  kullanıcıları için bir `IPermissionResolver` kaydedin; izinler sunucuda çözüldüğü için host onsuz açılmaz.
- `--db SqlServer|PostgreSql`: bütün modül context'lerinin veritabanı. Host seçer (`Program.cs`'te `AddModuleDatabase`)
  ve her context'in migration'larını Api projesinde tutar; modüller veritabanı seçmez. PostgreSQL'in sağlayıcısı ve
  sürücüsü `PostgreSQL` lisanslıdır, üretilen projenin lisans kapısında (`eng/check-licenses.sh`) adıyla istisnadır.
  Sonradan değiştirmek için bkz. [Veritabanı & Migration](#veritabanı--migration).
- `--multitenancy` (varsayılan kapalı): host'a `NovaCore.MultiTenancy` eklentisini bağlar (`AddCoreMultiTenancy`, kurum
  store'unun context'i ve migration'ları, `MultiTenancy:Roles`'ta örnek `Editor` ve `Viewer` rolleri). Todos'un kayıtları
  kuruma aittir ve `/api/v1/tenants/{tenant}/todos` altında yalnız o kurumun üyesine açılır (`RequireTenant()`); izni
  üyenin o kurumdaki rolü verir. Testler kurumu ve üyeyi `TenantDirectory` ile açar. Rehber:
  [Çok kiracılılık](#çok-kiracılılık).

### Şablon ne üretir

| Yol | İçerik |
|---|---|
| `src/Api/<Ad>.Api` | `Program.cs` (kompozisyon kökü, veritabanı seçimi dahil), üretim kontrol listesini yorum olarak taşıyan `appsettings.json`, Development dışı health probe örneği; seçilen veritabanında her context'in migration'ları (`Todos/`, BuiltIn'de `Identity/`) ve `dotnet ef`'in onları kurduğu `DesignTimeDatabase` |
| `src/Modules/Todos/<Ad>.Modules.Todos` | Örnek modül: dört slice (oluştur, oku, sayfalı listele, tamamla), izinler, validation, `Result` → ProblemDetails, `todos` şeması, outbox. Veritabanı seçmez. Kendi modülünüzü yanına ekleyin (bkz. [Yeni Modül Ekleme](#yeni-modül-ekleme)), örneği silin |
| `tests/<Ad>.Api.Tests` | `WebApplicationFactory` + in-memory SQLite + bellek içi OpenID Connect issuer; izinler `CreateClientWithPermissions(...)` ile verilir |
| `.github/workflows/ci.yml` | Restore (NuGet audit), lisans kapısı, build, test, context başına migration kontrolü, varsayılan dalda migration bundle'ları, açık paket kontrolü. Secret gerekmez: paketler nuget.org'dan gelir. Action'lar commit SHA'sına sabit, job izinleri en az düzeyde |
| `.github/dependabot.yml` | NuGet paketlerini ve action SHA'larını haftalık günceller (7 gün bekleme). `BMD.NovaCore.*` tek PR'da birlikte gelir; kalan paketlerin minor ve patch güncellemeleri iki grupta (Microsoft/System ve diğerleri), major'ları tek tek. Token gerekmez |
| Kök | `nuget.config`, `Directory.Build.props` (uyarılar hata, analyzer'lar, NuGet audit), `Directory.Packages.props` (merkezi sürümler, `NovaCoreVersion`), `global.json`, `.editorconfig`, `.config/dotnet-tools.json` (dotnet-ef, nuget-license), `eng/check-licenses.sh` (lisans kapısı ve projenin adlı istisnaları) |

Log hattı tektir: `AddCoreObservability` log, metrik ve trace'i OpenTelemetry'den geçirir, `OTEL_EXPORTER_OTLP_ENDPOINT`
varsa OTLP'ye gönderir. Kaynağın `service.version`'ı host'un verdiği assembly'nin sürümüdür (`AddCoreObservability(typeof(Program).Assembly)`);
assembly verilmezse sürüm raporlanmaz. Serilog eklentisi (`BMD.NovaCore.Serilog`) isteyen proje için ayrıca durur.

### Sorumluluk modeli

| Katman | İçerik | Sahibi | Nasıl değişir |
|---|---|---|---|
| **Paketler** | Doğru yapılması zor, güvenlik açısından kritik ve her projede aynı olması gereken mekanizmalar | NovaCore | SemVer sürümü, PublicAPI takibi, CHANGELOG |
| **Şablon çıktısı** | `Program.cs`, `appsettings*.json`, test projesi, CI, örnek modül | Üretildiği andan itibaren proje | Projede düzenlenir; paket güncellemesi bu kodu değiştirmez |
| **Proje** | İş modülleri, ortam kararları, işletim | Proje | — |

Bir şeyin nereye gideceğine karar kuralı: güvenlik ya da tutarlılık için kritik, doğru yapılması zor ve en az iki
projede gereken → paket. İskeleti ortak ama değeri projeye göre değişen → şablon. Ortama bağlı (proxy, anahtar deposu,
secret deposu, veritabanı hesabı, IdP barındırma) → proje; paket yalnızca doğru yeri ve sırayı sağlar.

| Konu | Paket | Şablon | Proje |
|---|---|---|---|
| HTTP pipeline | `UseCoreWeb` sırayı belirler (forwarded headers, security headers, exception handler, CORS, rate limiter, kimlik doğrulama, yetkilendirme) | `UseCoreWeb`'i çağırır | Kendi middleware'ini `UseCoreWeb`'den sonra ekler |
| Token doğrulama | JwtBearer, yalnızca asimetrik, `Jwt:Authority` | `Jwt:Authority`/`Audience` değerleri | IdP'yi seçer ve işletir |
| Yetkilendirme | `RequirePermission`, varsayılan kapalı (fallback policy), izin önbelleği, resolver sözleşmesi | Örnek modülün izinleri | İzin tanımları, harici IdP'de resolver, **nesne düzeyi yetki** |
| Hata sözleşmesi | ProblemDetails, `Result` → HTTP, exception eşlemesi | — | Domain hataları, kendi `IExceptionHandler`'ları |
| Veri | `AddModuleDatabase` (sağlayıcı tek yerde), `AddModuleDbContext` (şema ve geçmiş tablosu), outbox, audit | Sağlayıcı (`--db`), migration'lar, migration bundle'ları | Şema, migration üretimi ve **uygulanması**, yedekleme |
| Çok kiracılılık | Kurum çözümü ve doğrulaması, izolasyon, outbox'ta kurum, üyelik izinleri, yaşam döngüsü ve silme (eklenti) | `--multitenancy`, örnek roller, kurum kapsamlı Todos | Roller, kurum açma ve davet uçları, saklama işi, RLS ([rehber](#çok-kiracılılık)) |
| Gözlem | OpenTelemetry ve Serilog eklentileri | OpenTelemetry hattı | Backend (OTLP collector), alarmlar |
| Proxy ve TLS | `UseForwardedHeaders` en başta, güvenilen proxy listesi doğrulanır | `ForwardedHeaders:*` | Reverse proxy, TLS sertifikası, HTTPS yönlendirmesi |
| Data Protection | Kimlik eklentisi Development dışında anahtar deposu yoksa açılmaz | Kontrol listesinde | Anahtar deposu (volume, veritabanı, Key Vault) |
| Health | Kontroller (her modül DB'si, liveness) | Yönetim portunda probe örneği | Orchestrator probe ayarı |
| Frontend kimliği | — | — | BFF ya da server-rendered UI (aşağıda) |
| Test | — | Test projesi, factory, test IdP | Testler |

### Yeni proje kontrol listesi

Üretilen `appsettings.json`'daki `PRODUCTION:` notları aynı listedir.

- [ ] `Jwt:Authority` ve `Jwt:Audience`. BuiltIn: host'un public https adresi. External: sağlayıcının issuer adresi ve
      bir `IPermissionResolver`.
- [ ] `Cors:AllowedOrigins`: tarayıcıdan çağıracak origin'ler. Liste boşsa Development dışında hiçbir origin'e izin yok.
- [ ] `AllowedHosts`: API'nin cevap verdiği alan adları (şablonda `*`).
- [ ] Bağlantı dizesi. Şablondaki dize (SQL Server'da Windows kimlik doğrulaması, PostgreSQL'de parolasız) yalnızca
      yereldir; parola user-secrets ya da ortamdan gelir, uygulamanın hesabı DDL yetkisi taşımaz.
- [ ] Migration'lar CI'ın bundle'larıyla, ayrı bir hesapla uygulanır; `Database:ApplyMigrations` Development dışında `false`.
- [ ] Reverse proxy arkasındaysa `ForwardedHeaders:KnownProxies`/`KnownIPNetworks`. TLS ve HTTPS yönlendirmesi edge'de.
- [ ] Probe'lar: `HealthChecks:ProbePort` ve host'un o portu da dinlemesi (`ASPNETCORE_HTTP_PORTS=8080;8081`).
- [ ] `OTEL_EXPORTER_OTLP_ENDPOINT`: log, metrik ve trace'in gideceği collector.
- [ ] Secret'lar Development'ta user-secrets'ta, diğer ortamlarda ortam değişkeninde ya da bir vault'ta.
- [ ] Yalnızca BuiltIn, eksikse host açılmaz: OpenIddict imza ve şifreleme sertifikaları
      (`services.AddOpenIddict().AddServer(s => s.AddSigningCertificate(...).AddEncryptionCertificate(...))`), gerçek
      bir `IEmailSender` (onay ve parola sıfırlama linkleri), bir Data Protection anahtar deposu
      (`services.AddDataProtection().PersistKeysTo...(...)`). Seed yöneticisinin parolası ve client secret'ları secret
      deposundan.

### Ayarları ezmek

Paketler ayarlarını options pattern'le kurar, kayıt anında hiçbir değer okunmaz. Bu yüzden proje her birini
`Program.cs`'te, ilgili `AddCore*` çağrısından sonra değiştirebilir: `services.Configure<T>` paketin `Configure`'ından
sonra, `services.PostConfigure<T>` bütün `Configure`'lardan sonra çalışır.

| Options | Paketin kurduğu | Not |
|---|---|---|
| `JwtBearerOptions` (`JwtBearerDefaults.AuthenticationScheme`) | `Authority`, audience, yalnızca asimetrik algoritmalar, `ClockSkew` 30 sn, `MapInboundClaims = false` | **`Configure` kullanın, `PostConfigure` değil:** JwtBearer discovery'yi kendi `PostConfigure`'ında `Authority`'den kurar, sonra değişen `Authority` etkisiz kalır |
| `AuthorizationOptions` | `FallbackPolicy` = kimliği doğrulanmış kullanıcı | Açık uç için policy'yi gevşetmek yerine o uca `.AllowAnonymous()` |
| `RateLimiterOptions` | İstemci başına (IPv4 adresi ya da IPv6 /64) global fixed-window (`RateLimiting:*`), `"strict"` policy; limiter süreyi bildiriyorsa 429'a `Retry-After` yazan `OnRejected` | Kendi policy'lerinizi `AddPolicy` ile ekleyin. Kendi `OnRejected`'ınız (`AddCoreWeb`'den önce ya da sonra) paketinkinin yerine geçer, zincirlenmez: `Retry-After`'ı da siz yazarsınız. `OnRejected`'ı olan bir `IRateLimiterPolicy` de kendi uçlarında aynı şekilde geçerlidir |
| `CorsOptions` | `CoreWebExtensions.CorsPolicyName` policy'si, `Cors:AllowedOrigins`'ten; `Retry-After`'ı tarayıcı koduna açar | Aynı adla `AddPolicy` policy'yi değiştirir |
| `ForwardedHeadersOptions` | `ForwardedHeaders:*` doluysa yalnızca `X-Forwarded-For` ve `X-Forwarded-Proto`, yalnızca listedekilerden | |
| `ExceptionHandlerOptions`, `ProblemDetailsOptions` | Exception → durum kodu ve ProblemDetails (`traceId`, `instance`) | Bir exception'ı kendiniz eşlemek için `IExceptionHandler` kaydedin: paketin eşlemesi middleware'in yedek yolunda olduğu için sizinki her zaman önce çalışır |
| `HybridCacheOptions` | Varsayılan süre `Cache:DefaultExpiration` | L2 için bir `IDistributedCache` (Redis) kaydetmek yeter |
| `OpenApiOptions` (belge `v1`) | Bearer security scheme | Kendi transformer'larınızı ekleyin |
| Kimlik eklentisi: `IdentityOptions`, `PasswordHasherOptions`, `DataProtectionTokenProviderOptions`, uygulama cookie'si, `OpenIddictServerOptions` | Parola en az 15 (yaygın parola listesiyle), lockout 5 deneme / 15 dk, onaylı e-posta, PBKDF2 600.000, onay token'ı 6 saat, cookie 30 dk kayan, access token 15 dk, refresh 7 gün | Değerleri yükseltmek serbest; düşürmek eklentinin güvenlik varsayımlarını bozar (bkz. [Güvenlik](#güvenlik--yetkilendirme)) |

```csharp
// Program.cs: AddCoreWeb'den sonra
builder.Services.Configure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme,
    options => options.TokenValidationParameters.ClockSkew = TimeSpan.FromSeconds(10));
builder.Services.PostConfigure<RateLimiterOptions>(options => options.AddPolicy("uploads", context =>
    RateLimitPartition.GetConcurrencyLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "anonymous",
        _ => new ConcurrencyLimiterOptions { PermitLimit = 2, QueueLimit = 0 })));
```

Ezilemeyenler:

- `UseCoreWeb`'in middleware sırası. Kimlik doğrulama ile yetkilendirme arasında bir yer yoktur ve gerekmez: izinler ve
  isteğin kurumu kimlik doğrulamanın içinde çözülür (`IClaimsTransformation`), askıdaki kurum da orada elenir; projenin
  middleware'i `UseCoreWeb`'den sonra, endpoint'ten önce çalışır (DECISIONS D-070 (5)).
- İzin çözümünün kendisi. Başka bir `IClaimsTransformation` kayıtlıysa host açılmaz (framework'ün no-op'u hariç);
  izin eklemenin yolu bir `IPermissionResolver` daha kaydetmektir, çekirdek hepsini sorar ve birleştirir.
- İzin önbelleğinin anahtarı (`sub` + security stamp + istenen kurum) ve outbox ile token temizliğinin sabitleri (5 sn
  tur, 10 deneme, 7 gün saklama; 14 gün).

Bunlar bir proje ihtiyaç duyunca açılır (DECISIONS Y-48, Y-19).

### Nesne düzeyi yetki

`RequirePermission` işlev düzeyindedir: "bu kullanıcı todo tamamlayabilir mi". "Bu kullanıcı **bu** todo'yu
tamamlayabilir mi" sorusu kaydın kendisine bakar ve projenindir. OWASP API Security Top 10'da birinci sıradaki risk
budur (API1:2023 Broken Object Level Authorization). Microsoft'un yolu resource-based authorization'dır:

```csharp
// Kaydın sahibi: oluşturan handler ICurrentUser.UserId'yi (token'daki sub) yazar. CreatedBy de sub'ı tutar, ama
// denetim içindir; sahiplik için değil.
public sealed class TodoOwnerRequirement : IAuthorizationRequirement;

internal sealed class TodoOwnerHandler : AuthorizationHandler<TodoOwnerRequirement, Todo>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context, TodoOwnerRequirement requirement, Todo todo)
    {
        if (todo.OwnerId == context.User.FindFirstValue(NovaClaims.Subject))
            context.Succeed(requirement);
        return Task.CompletedTask;
    }
}

// Modülün AddModule'ünde: services.AddSingleton<IAuthorizationHandler, TodoOwnerHandler>();
// Handler'da, kaydı okuduktan sonra (ClaimsPrincipal user ve IAuthorizationService authorization parametreleriyle):
if (!(await authorization.AuthorizeAsync(user, todo, new TodoOwnerRequirement())).Succeeded)
    return Result.Failure(Error.NotFound("todo.not_found", $"Todo '{id}' was not found.")).ToHttpResult();
```

Başkasının kaydına 404 dönmek kaydın varlığını da gizler. Listelerde aynı kural sorguya girer
(`Where(t => t.OwnerId == currentUser.UserId)`): sayfalanmış bir listeyi bellekte süzmek sayfaları bozar.

### Çok kiracılılık

Birçok kuruma satılan bir ürünün ortak altyapısı isteğe bağlı `BMD.NovaCore.MultiTenancy` eklentisindedir; çekirdek
kurum izolasyonunu her modül context'ine kendisi uygular. Model (DECISIONS D-069, D-070, D-076): kişi başına tek hesap
kimlik sağlayıcıda, kurum ve üyelik uygulamada. Token kurum taşımaz; kurum her istekte gelir ve sunucu her istekte
çağıranın orada üye olduğunu ve kurumun açık olduğunu doğrular. Kurumlar tek veritabanını paylaşır, satırlar `TenantId`
ile ayrılır. Şablonda `--multitenancy` bunların hepsini bağlar.

```csharp
// Program.cs
builder.AddCoreMultiTenancy();                                      // kurum route değerinden: /api/v1/tenants/{tenant}/...
builder.Services.AddModuleDbContext<MultiTenancyDbContext>(         // kurumlar ve üyelikler, şema "tenancy";
    MultiTenancyDbContext.Schema, (_, _) => { });                   // migration'ları her context'inki gibi host'ta
```

```jsonc
"MultiTenancy": {
  "Roles": {                                       // ürünün rolleri ve kurumdaki izinleri; yerleşik rol yok
    "Editor": [ "todos:items:read", "todos:items:write" ],
    "Viewer": [ "todos:items:read" ]
  }
}
```

**Kurum çözümü.** Kurum varsayılan olarak `tenant` route değeridir (Guid): iki sekmede iki kurum açılabilir ve OpenAPI
belgesinde görünür. Başka bir kaynak için delege overload'u: `builder.AddCoreMultiTenancy(context =>
context.Request.Headers["X-Tenant"])` (alan adı ya da sorgu dizesi de olur; Guid olmayan değer kurum adlandırmaz).
İstek adlandırdığı kurumda yalnız çağıranın (`sub`) orada üyeliği varsa ve kurum açıksa çalışır. Aksi hâlde isteğin
kurumu yoktur: kurum varlıkları okunmaz ve yazılamaz, `RequireTenant()` 403 döner (anonim istek 401); var olmayan kurum
da aynı 403'ü alır. Karar izinlerle aynı önbellek girdisindedir (anahtar `sub` + security stamp + istenen kurum,
`Cache:PermissionExpiration`). Kurum seçici için `TenantDirectory.TenantsOfAsync(sub)` çağıranın açık kurumlarını ve
oradaki rollerini verir (askıdaki ve kapalılar için `MembershipsOfAsync`, aşağıda). Modül eklentiye bağlanmaz: `ITenantEntity` Abstractions'ta, `RequireTenant()` AspNetCore'da.

```csharp
var group = endpoints.MapGroup("/api/v1/tenants/{tenant:guid}/todos").RequireTenant();   // her uç ayrıca RequirePermission
```

**Üyelik ve roller.** `TenantDirectory` (scoped): `CreateAsync(name)`, `AddMemberAsync(tenant, sub, roles)` (üyenin
rollerini de değiştirir; listede olmayan rol `tenant.unknown_role`), `RemoveMemberAsync`. Eklenti HTTP ucu açmaz: kurumu
kimin açacağı, davet ve onay akışı ürünündür; uçlar bu servisin üzerine kurulur. Çekirdek bütün `IPermissionResolver`'ları
sorar: kimlik sağlayıcının platform izinleri ve üyeliğin kurum izinleri birlikte gelir. Kurumu çözülmüş bir istekte rolün
izinleri isteğin çağırdığı her uçta geçerlidir; bu yüzden bir kurum rolü yalnız kurum uçlarının izinlerini listeler,
platformunkileri (`identity:*`) asla; `identity:` önekli bir izin listelenirse uygulama açılmaz. Şablonun BuiltIn + `--multitenancy` bileşiminde `Identity:Seed:UserPermissions`
aynı nedenle boştur: platform rolünün izni her kurumda geçerli olurdu. Bir üyelik değişikliği bu sunucuda sonraki istekte
etkilidir, başka sunucunun belleğinde en geç `Cache:PermissionExpiration` sonra.

**Üyeler, kişinin kurumları ve kurum adı.** Hiçbiri yetki denetlemez ve kapsamın kurumuna bakmaz: verilen kurumla ya
da kişiyle çalışır, kimin sorabileceğini çağıran uç denetler.

- `MembersAsync(tenant)`: bir kurumun bütün üyeleri, `sub` ve rolleriyle, kurum hangi durumda olursa olsun. Üyesi olmayan
  kurum boş liste, var olmayan kurum `tenant.not_found` döner. Ad ve e-posta yoktur: eklenti kimlik sağlayıcıyı tanımaz.
- `MemberAsync(tenant, sub)`: tek bir üye, o kurumdaki rolleriyle; bütün listeyi okumaz. Kişi üye değilse ya da kurum
  yoksa `null`.
- `MembershipsOfAsync(sub)`: kişinin bütün üyelikleri, kurumun adı ve durumuyla (`TenantStatus`). "Bu kişi başka kuruma
  bağlı değil" gibi bir güvenlik kuralı bunu sorar: `TenantsOfAsync` yalnız açık kurumları verir, askıdaki ya da kapalı
  bir kurum ise yeniden açılabilir.
- `RenameAsync(tenant, name)`: ad kuralları `CreateAsync`'inkiyle aynıdır (boş olamaz, en çok 200 karakter; uymayan ad
  `ArgumentException` atar). Açık, askıdaki ve kapalı kurumun adı değişir, durumu ve saklama süresi değişmez; silinen
  kurumda `tenant.deleting`. Adı hiçbir önbellek tutmaz, yeni ad sonraki okumada görünür.

**İzolasyon.** Kurumun bir varlığı `ITenantEntity` uygular (`public Guid TenantId { get; set; }`, kalıtımda kök tipte;
yeni varlıkta boş bırakılır). Başka bir şey gerekmez, `AddModuleDbContext` her modül context'ine şunları ekler:

- adlı bir sorgu filtresi (`TenantQueryFilter.Name`): sorgu yalnız kapsamın kurumunun satırlarını okur, kurum yoksa
  hiçbirini; `ExecuteUpdate`/`ExecuteDelete` de yalnız onlara ulaşır;
- yazma koruması: yeni satır kapsamın kurumunu alır; başka kurumun satırını ekleyen, değiştiren ya da silen, bir satırı
  başka kuruma taşıyan ya da kurumsuz kapsamda kurum satırı yazan kayıt `InvalidOperationException` atar (yalnız
  satırın sahip olduğu bir owned entity değişse de); `TenantId`
  bir concurrency token'dır, `UPDATE`/`DELETE` satırı kurumuyla birlikte arar: başka kurumun satırını anahtarıyla adlayıp
  bu kurumu taşıyan kopuk bir kopya hiçbir şeyi değiştirmez, kayıt `DbUpdateConcurrencyException` atar (o satırın kendi
  tablosundaki owned entity'leri için de);
- parametresiz `IgnoreQueryFilters()` kurum varlığı olan context'te hata verir; modülün kendi adlı filtresini kapatmak
  (`IgnoreQueryFilters(["Unarchived"])`) kurum filtresini yerinde bırakır.

EF Core'un süzemediği bir kurum varlığı (owned tip, kökü kurum varlığı olmayan türetilmiş tip) model kurulurken hata
verir. Index'leri `TenantId` ile başlatın: her sorgu kurumla süzülür (şablon: `(TenantId, Title)`). Filtre ve koruma
kazaları önler (Microsoft: filtre geliştiricinin "kazara" başka kurumun verisine erişmesini engeller); kasıtlı yollar
açıktır: filtreyi adıyla kapatmak, `ExecuteUpdate` ile `TenantId`'yi değiştirmek, ham SQL. Veritabanı düzeyindeki arka
durak RLS'tir (aşağıda).

**Sistem işi ve kurumlar arası okuma.** "Hepsini gör" bayrağı yoktur. İstek dışı bir iş bir kurumun kapsamında koşar;
kapsamın kurumu bir kez verilir ve değişmez:

```csharp
await using var scope = scopeFactory.CreateAsyncScope();
scope.ServiceProvider.GetRequiredService<TenantContext>().Use(tenantId);   // başka bir kuruma geçmek hata verir
var todos = scope.ServiceProvider.GetRequiredService<TodosDbContext>();
```

Birden çok kurumdaki iş kurum başına bir kapsamla yürür. Kurumlar arası okuma (rapor, destek) filtreyi adıyla, açıkça
kapatır: `IgnoreQueryFilters([TenantQueryFilter.Name])`. Yazma koruması orada da geçerlidir: okunan başka kurumun
satırı o kapsamda kaydedilemez.

**Arka plan işleri.** Bir istekte kaydedilen domain event'i isteğin kurumunu ve trace'ini outbox'a yazar
(`outbox_messages.TenantId`, `TraceParent`); dağıtıcı handler'ları o kurumun kapsamında ve isteğin trace'inde bir
`process {event}` consumer span'inde çalıştırır. Event'in kendisi kurum taşımaz. Kurumsuz kaydedilen event'in
handler'ları kurumsuz çalışır (kurum satırları görünmez). Span'ler `AddCoreObservability`'nin dinlediği
`NovaCore.EntityFrameworkCore` kaynağındadır.

**Yaşam döngüsü ve silme** (`TenantDirectory`; her durum değişikliği kurumun önbellekteki kararlarını düşürür):

| Durum | Ne olur | Geçiş |
|---|---|---|
| Açık (`Active`) | Üyeler çalışır | `SuspendAsync` → askıda, `CloseAsync` → kapalı |
| Askıda (`Suspended`) | Kurum çözülmez, üyeler bütün erişimini kaybeder; veri kalır | `ActivateAsync` → açık, `CloseAsync` → kapalı |
| Kapalı (`Closed`) | Askıdaki gibi; saklama süresi başlar | `ActivateAsync` → açık (yeniden katılım), `DeleteAsync` → silinir; `SuspendAsync` reddedilir (`tenant.closed`) |
| Siliniyor (`Deleting`) | `DeleteAsync` kurumu sahiplendi; askıdaki gibi | `DeleteAsync` (tekrar) → silinir; diğer geçişler reddedilir (`tenant.deleting`) |

`DeleteAsync` yalnız kapalı kurumda çalışır (yoksa `tenant.not_closed`) ve geri alınamaz: kurumun her modül
context'indeki satırlarını (`TenantData`: context başına tek transaction, bağımlı önce), outbox mesajlarını, üyeliklerini
ve kurumun kendisini siler. Kurumu önce tek bir koşullu güncellemeyle `Deleting` yapar, durum geçişleri de koşulludur:
silmeyle yarışan bir yeniden açılış ya önce gelir (silme reddedilir) ya da reddedilir. Yarıda kalan çağrı kurumu
`Deleting`'de bırakır, `ClosedBeforeAsync` onu da döndürür; tekrarlanan çağrı bitirir. Sınırlar: TPT ya da TPC ile eşlenmiş kurum varlığı silinemez,
çağrı hata verir (toplu silme tek tabloya etki eder); kurum varlığı olmayan bir tipin kurum satırına işaret eden satırı, FK'si cascade değilse
silmeyi durdurur. Saklama süresini ve zamanlamayı ürün seçer (yasal gereklilik); NovaCore zamanlamaz, ayar eklemez:

```csharp
foreach (var tenant in await directory.ClosedBeforeAsync(time.GetUtcNow() - retention, cancellationToken))
    await directory.DeleteAsync(tenant, cancellationToken);
```

#### Veritabanı arka durağı: RLS

Row-level security, filtreyi adıyla kapatan sorguyu, `TenantId`'yi değiştiren `ExecuteUpdate`'i ve ham SQL'i de
veritabanında durdurur. Paketlerde değildir (D-069 (5)): sağlayıcıya özgüdür, bu yüzden host'a aittir. SQL host'un o
sağlayıcı için tuttuğu migration'a (`migrationBuilder.Sql(...)`, her ifade ayrı bir çağrı), interceptor
`AddModuleDatabase`'e girer. Aşağıdaki iki örnek SQL Server ve PostgreSQL'de ölçüldü (RESEARCH R-134): kurumun satırları
EF filtresi kapalıyken de yalnız kapsamın kurumuna görünür, kurumsuz kapsam hiçbirini görmez, başka kuruma ekleme ve
`ExecuteUpdate` ile taşıma reddedilir, `TenantData` silmeyi yapar.

Interceptor kapsamın kurumunu bağlantının oturumuna her açılışta yazar: EF bir sorgu ya da kayıt için bağlantıyı açıp
kapatır, havuz da yeniden kullanılan bağlantının oturumunu sıfırlar.

```csharp
// SQL Server: kurum SESSION_CONTEXT'e, bağlantı havuza dönene kadar değiştirilemez (@read_only = 1); kurumsuzda NULL.
internal sealed class TenantSessionContext(TenantContext tenant) : DbConnectionInterceptor
{
    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        using var command = Command(connection);
        command.ExecuteNonQuery();
    }

    public override async Task ConnectionOpenedAsync(
        DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        await using var command = Command(connection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private DbCommand Command(DbConnection connection)
    {
        var command = connection.CreateCommand();
        command.CommandText = "EXEC sys.sp_set_session_context @key = N'TenantId', @value = @tenant, @read_only = 1;";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@tenant";
        parameter.DbType = DbType.Guid;
        parameter.Value = tenant.TenantId is { } id ? id : DBNull.Value;
        command.Parameters.Add(parameter);
        return command;
    }
}

// Program.cs: context başına bir örnek, kapsamın TenantContext'iyle (bağlantı interceptor'ı singleton değildir)
builder.Services.AddModuleDatabase((services, db) => db
    .UseSqlServer(services.GetRequiredService<IConfiguration>().GetConnectionString("Database"),
        sql => sql.MigrationsAssembly(typeof(Program).Assembly).EnableRetryOnFailure())
    .AddInterceptors(new TenantSessionContext(services.GetRequiredService<TenantContext>())));
```

```csharp
// SQL Server migration'ı (Todos'un tablosu todos.items); Down: DROP SECURITY POLICY, sonra DROP FUNCTION
migrationBuilder.Sql("IF SCHEMA_ID(N'security') IS NULL EXEC(N'CREATE SCHEMA security');");
migrationBuilder.Sql("""
    CREATE FUNCTION security.todos_tenant(@TenantId uniqueidentifier)
        RETURNS TABLE
        WITH SCHEMABINDING
    AS
        RETURN SELECT 1 AS allowed
        WHERE @TenantId = CAST(SESSION_CONTEXT(N'TenantId') AS uniqueidentifier);
    """);
migrationBuilder.Sql("""
    CREATE SECURITY POLICY security.todos_tenant_isolation
        ADD FILTER PREDICATE security.todos_tenant(TenantId) ON todos.items,
        ADD BLOCK PREDICATE security.todos_tenant(TenantId) ON todos.items AFTER INSERT,
        ADD BLOCK PREDICATE security.todos_tenant(TenantId) ON todos.items AFTER UPDATE
        WITH (STATE = ON);
    """);
```

PostgreSQL'de interceptor yalnız komutta ayrılır (sınıfın adı `TenantSessionSetting` olsun); kurumsuz kapsamda boş dize
yazar, çünkü Npgsql'in sıfırlaması `No Reset On Close=true` ile kapatılabilir ve o zaman önceki kurumun değeri bağlantıda
kalır (ölçüldü):

```csharp
command.CommandText = "SELECT set_config('app.tenant_id', @tenant, false);";   // false: oturum boyunca, transaction'dan bağımsız
parameter.ParameterName = "tenant";
parameter.DbType = DbType.String;
parameter.Value = tenant.TenantId?.ToString() ?? string.Empty;
```

```csharp
// PostgreSQL migration'ı; Down: DROP POLICY tenant_isolation ON todos.items, sonra DISABLE ROW LEVEL SECURITY
migrationBuilder.Sql("ALTER TABLE todos.items ENABLE ROW LEVEL SECURITY;");
migrationBuilder.Sql("""
    CREATE POLICY tenant_isolation ON todos.items
        USING ("TenantId" = NULLIF(current_setting('app.tenant_id', true), '')::uuid);
    """);
```

Yalnız `USING`'li bir `ALL` politikası onu eklenen ve güncellenen satırlara da uygular (`WITH CHECK` yerine). Sıfırlanan
bir bağlantıda ayar NULL değil boş dize okunur (ölçüldü); `NULLIF` olmasa `''::uuid` her kurumsuz sorguyu hataya düşürürdü.

Bilinmesi gerekenler:

- **Kurumsuz kapsam hiçbir satır görmez ve yazamaz**, EF filtresi gibi; normal kod farkı görmez. Ama filtreyi adıyla
  kapatan kurumlar arası okuma da yalnız kapsamın kurumunu görür. Böyle bir okuma kurum başına bir kapsamla yürür ya da
  politikanın kabul ettiği ayrı bir hesapla bağlanır (Microsoft: bütün satırları görmesi gereken hesap için politika
  "must be written to allow that").
- **Hesaplar:** SQL Server'da politika dbo dahil her kullanıcıya uygulanır: bir migration'ın kurum tablosundaki veri
  adımı satır görmez; o adım politikayı kapatır (`ALTER SECURITY POLICY ... WITH (STATE = OFF)`) ya da kurum başına
  yazılır. PostgreSQL'de superuser'lar ve `BYPASSRLS` rolleri politikayı her zaman atlar, tablonun sahibi de
  `ALTER TABLE ... FORCE ROW LEVEL SECURITY` olmadıkça: uygulama ikisi de olmayan, tablolara sahip olmayan bir rolle
  bağlanır (migration'ları ayrı hesap uygular, kontrol listesi). Uygulama tablolara sahipse (`Database:ApplyMigrations`
  tek hesapla) `FORCE` eklenir.
- **Maliyet:** her bağlantı açılışında bir gidiş dönüş daha (EF her sorgu ve kayıt için bir bağlantı açar).
- **SQL Server'ın bilinen sorunu:** Microsoft, `SESSION_CONTEXT`'in paralel bir planda, oturum yeniden kullanıma
  sıfırlanırken hata ya da yanlış sonuç verebildiğini yazıyor (SQL Server 2019 CU14 ve sonrası); geçici çözüm trace flag
  11042 (`SESSION_CONTEXT`'i seri çalıştırır). Havuzlu bağlantıyla kullanılan bu kalıp tam o durumdur.

### Kendi giriş ekranı

Kimlik eklentisinin HTML sayfaları (`/account/*`) varsayılan yedektir. Kendi giriş, şifre yenileme ve davet ekranını
çizen proje JSON uçlarını kullanır; güvenlik kuralları (kilit, aynı cevap, sahte hash, 2FA, kod sayımı) pakettedir,
proje yalnız ekranı ve metinleri yazar (D-090, D-091).

**Akış (Authorization Code + PKCE değişmez):**

1. İstemci uygulaması `/connect/authorize`'a gider. Oturumsuz tarayıcı `Identity:SignIn:LoginPath`'e (ör. `/sign-in`)
   yönlenir, istek `ReturnUrl` olarak sorgudadır. Ayar boşsa `/account/login`.
2. Ekran `GET /api/v1/auth/session/antiforgery` ile token'ı alır (`{ token, headerName }`) ve her POST'ta
   `X-XSRF-TOKEN` başlığında geri yollar.
3. `POST /api/v1/auth/session/login` (`{ email, password, returnUrl }`) → `200 { status, returnUrl }`. `status`
   `signed_in` ise ekran `returnUrl`'e gider; `two_factor_required` ise kod alanını gösterir ve
   `POST /api/v1/auth/session/login/2fa` (`{ code, returnUrl }`) çağırır (authenticator ya da kurtarma kodu).
4. Giriş ucu token vermez; sağlayıcının oturum çerezini açar. `/connect/authorize` kodu verir, istemci kodu
   `/connect/token`'da PKCE ile token'a çevirir.
5. **Çıkış:** `POST /api/v1/auth/session/logout` (gövdesiz, antiforgery başlığıyla) → `204`. Bu tarayıcıdaki sağlayıcı
   oturumunu ve yarım kalmış 2FA adımını siler; oturum yoksa da `204` döner. Sonraki `/connect/authorize` yeniden giriş
   ister. Token iptal etmez: istemci refresh token'ını `POST /connect/revoke` ile iptal eder, access token süresi
   dolunca biter. Her yerden çıkış ayrı uçtur (`POST /api/v1/auth/logout-all`, bearer token ister). Tarayıcıyı
   yönlendirerek çıkış `/connect/endsession`'da kalır.

**Antiforgery token'ı ve giriş:** token, isteğin bearer kimliğine bağlıdır, oturum çerezine değil. Girişten önce alınan
token girişten sonra da, çıkışta da geçer; yeniden almak gerekmez. `/api/v1/auth/session/*` isteklerine `Authorization`
başlığı eklemeyin: başlıksız alınan token başlıklı istekte `account.antiforgery_invalid` döner (her isteğe bearer ekleyen
HTTP istemcisinde bu yolu hariç tutun).

**Aynı kaynak kuralı:** ekran kimlik sağlayıcıyla aynı origin'den sunulur (host'un statik dosyaları ya da önündeki ters
proxy). Uçlarda CORS kapalıdır (RFC 9700 §2.6) ve `returnUrl` yalnız bu host'un yolu olabilir. Geliştirmede SPA'nın dev
sunucusu (Vite vb.) `/api`, `/connect` ve `/.well-known` isteklerini host'a proxy'ler; tarayıcı tek origin görür.
Çerezler: uygulama çerezi `Secure` + `HttpOnly`, `SameSite=Lax` (istemciden `/connect/authorize`'a gezinme onu
taşımalı); antiforgery çerezi `SameSite=Strict`. Token tarayıcıya giriş ucundan hiç verilmez; ROPC yok.

**Şifre yenileme (kodla):** `POST /api/v1/auth/password/forgot` (`{ email }`) her adrese aynı `202`'yi döner, yalnız onaylı
hesaba 8 haneli bir kod e-postalanır (kaydı eşzamanlı bir yazmaya kaybeden kod gönderilmez). `POST /api/v1/auth/password/reset` (`{ email, code, newPassword }`): kod 15 dakika,
bir kez ve 5 yanlış denemeye kadar geçer; yeni kod eskisinin yerini alır; hesapta art arda 100 yanlış kod olunca kodlar
başarılı bir giriş ya da bağlantılı sıfırlamaya kadar çalışmaz. Her adres iki uçta da aynı sayıda hash işi yapar
(yanıt süresi hesabı ele vermez); eşzamanlı yanlış denemeler de koda ve hesabın serisine sayılır, sayılamayan deneme
karşılaştırılmaz ve kodu bitirir. Yanlış kod hesabı kilitlemez. Başarı bütün oturumları kapatır, giriş yapmaz. Bağlantılı yol (`/account/forgot-password`) yedek olarak kalır.

**Davet:** ürün kendi ucunda (kendi izniyle) `AccountInvitations.InviteAsync(email)` çağırır (`Result<Guid>`,
`.ToHttpResult(...)`); dönen `sub` ile üyeliği kendisi ekler (`TenantDirectory.AddMemberAsync(tenant, sub, roles)`).
E-postada kurumun adı da geçsin istenirse `InviteAsync(email, tenantName, ct)`: hazır metin adı encode ederek yazar, kendi göndericin onu
`AccountEmail.TenantName`'den alır. Adı istekten değil kayıtlı kurumdan ver; e-postaya kurumun id'si konmaz. 200 karakteri aşan ya da
kontrol karakteri içeren ad `invitation.invalid_tenant_name` (400). Platformun yöneticileri için
`POST /api/v1/admin/invitations` (`identity:invitations:create`). E-postadaki bağlantı `Identity:SignIn:InvitationPath`'i
(varsayılan `/accept-invitation`) `?token=` ile açar; ekran `POST /api/v1/auth/invitations/status` (`{ token }`) ile
adresi gösterir, `POST /api/v1/auth/invitations/accept` (`{ token, password }`) ile şifreyi kurar ve e-postayı onaylar.
Bağlantı 7 gün, bir kez geçer. Onaylı bir hesabın daveti şifre kurmaz (`invitation.account_exists`): kullanıcı kendi
şifresiyle girer, davet hesabı ele geçiremez. Denetim kaydı (`SECURITY invitation_created`) davet edilen hesabın ve
daveti yapanın (ucu çağıran oturum açmış kullanıcı, `ICurrentUser`) id'sini yazar.

**Davetsiz hesap açma:** `AccountInvitations.CreateAccountAsync(email, displayName, ct)` yalnız hesabı açar: şifresiz, onaysız,
`User` rolüyle; davet satırı ve e-posta yoktur, daveti ürün hazır olunca `InviteAsync` gönderir. Adresin hesabı varsa onun
id'sini döner ve adı dahil hiçbir şeyini değiştirmez; eşzamanlı iki çağrı tek hesap açar. Hatalar davetinkiyle aynıdır,
ayrıca 128 karakteri aşan ya da NUL karakteri içeren ad `invitation.invalid_display_name` (400). Açılan hesap `SECURITY account_created` olarak denetim
kaydına girer (hesabın ve açanın id'si). Yetkiyi çağıran uç denetler. Davetten önce hesaba kimse giremez: onay yeniden
istenemez, şifre yenileme e-postası gitmez. Kayıt açıksa adrese yapılan bir kayıt, davetli hesaptaki gibi posta kutusuna
şifre kurma bağlantısı yollar; adresin sahibi davetten önce girebilir, bu yüzden id'ye yalnız o kişinin hemen
kullanabileceği yetkiyi verin. **Kayıt açıksa dönen hesap, başkasının kendi şifresiyle kaydettiği onaysız bir hesap da
olabilir.** Davetin kabulü o şifreyi değiştirir; ama adresin sahibi önce kayıttan kalan onay bağlantısını açarsa o şifre
geçerli olur ve sonraki davet `invitation.account_exists` alır. Bu yüzden kayıt açıkken üyeliği ve yetkiyi hesap daveti
kabul ettikten sonra verin.

**Kaydı kapatmak:** `Identity:SignIn:AllowRegistration` (varsayılan `true`) `false` iken `POST /api/v1/auth/register`
eşlenmez: kimse kendi kendine kaydolamaz, hesaplar davetle (yukarıda) ya da admin API'siyle gelir. `confirm-email` ve
`resend-confirmation-email` eşli kalır: kayıt kapatılmadan önce açılmış onaysız hesaplar adresini yine onaylar.
Sağlayıcının kayıt için bir HTML sayfası yoktur; kayıt ekranı projenindir ve bu ayarla birlikte kaldırılır.

**Onaysız adrese ikinci kayıt (hesabın önceden ele geçirilmesi):** `POST /api/v1/auth/register` her adrese aynı `200`'ü
döner. Adresin onaysız bir hesabı varsa ve yeni kayıt başka bir şifreyle geldiyse iki kişi aynı adresi istiyordur; onay
linkini açan posta kutusunun sahibidir, ilk şifrenin sahibi olmayabilir (Sudhodanan ve Paverd, 2022). Bu yüzden hesabın
şifresi silinir (security stamp yenilenir, o ana kadar gönderilen bütün onay linkleri geçersizleşir) ve adrese
"Set your password" e-postası gider: `/account/reset-password` bağlantısı şifreyi kurar ve adresi aynı adımda onaylar,
davetin yaptığı gibi. Aynı şifreyle tekrar kayıt hiçbir şeyi değiştirmez (link `resend-confirmation-email` ile
istenir); onaylı hesaba kayıt da. Ekran için değişen bir şey yok: kayıt cevabı aynıdır, e-postadaki bağlantı
sağlayıcının sayfasını açar. **Bilinen davranış:** davet edilmiş, henüz şifresi olmayan bir hesabın adresine anonim
bir kayıt da bu yoldan geçer: davetliye "Set your password" (yeniden kayıt metinli) şifre kurma e-postası gider ve
`SECURITY registration_repeated` (Warning) audit olayı yazılır. Hesap değişmez ve şifreyi yine yalnız posta
kutusunun sahibi kurar (davetin ya da bu e-postanın bağlantısıyla); kayıt cevabı her adres için aynıdır. Bu bir açık
değildir, davranış değişmez (DECISIONS D-102 (6)).

**Hata kodları → ekran durumu** (ProblemDetails'in `code` alanı; metni ekran yazar):

| Kod | Durum | Ekran |
|---|---|---|
| `account.invalid_credentials` | 401 | "E-posta ya da şifre yanlış" (bilinmeyen hesap, yanlış şifre ve kilitli hesap aynı) |
| `account.email_not_confirmed` | 403 | "E-postanı onayla" (yalnız doğru şifreden sonra) |
| `account.invalid_code` | 401 | "Kod yanlış" |
| `account.two_factor_session_missing` | 401 | Şifre adımına dön |
| `account.antiforgery_invalid` | 400 | Token'ı yeniden al, isteği tekrarla |
| `account.invalid_reset_code` | 400 | "Kod geçersiz ya da süresi doldu; yeni kod iste" |
| `invitation.not_found` | 404 | "Bağlantı geçersiz" |
| `invitation.used` | 409 | "Davet kullanılmış; giriş yap" |
| `invitation.expired` | 410 | "Davetin süresi doldu; yenisini iste" |
| `invitation.account_exists` | 409 | "Hesabın var; şifrenle giriş yap" |
| `invitation.invalid_email` | 400 | Davet eden: "Bu adres hesap adı olamaz" (Identity'nin `AllowedUserNameCharacters`'ı) |
| `invitation.address_taken` | 409 | Davet eden: "Adres başka bir hesabın kullanıcı adı" |
| (doğrulama) | 400 | `errors` alanlarını göster. İki biçim: istek doğrulaması (DataAnnotations) PascalCase anahtar üretir (ör. `NewPassword`, `Password`); ucun kendi reddi camelCase'dir: parola politikası, yanlış parola ve kilit `password` (kayıt, parola değiştirme, yeniden doğrulama, davet kabulü), kodla sıfırlamada (`/auth/password/reset`) parola politikası `newPassword`, 2FA kodu `code`. Anahtarı büyük/küçük harfe duyarsız eşle |
| `account.too_many_emails` | 429 | "Bu adrese çok fazla e-posta istendi; biraz bekle". `Retry-After`: adresin penceresinden kalan saniye |
| (hız sınırı) | 429 | "Biraz bekle". `Retry-After`: beklenecek saniye (.NET 10'da en çok bir pencere: kalan süre değil, pencerenin tamamı) |

### Tarayıcı uygulamaları: BFF

Microsoft, web uygulamaları için tarayıcıda çalışan public OIDC/OAuth client'larını artık önermiyor; önerilen mimari
**Backend for Frontend**: token'lar sunucuda kalır, tarayıcıda yalnızca HttpOnly bir cookie olur. NovaCore'da bir BFF
paketi yok (iki proje ihtiyaç duyana kadar, Y-48). Seçenekler:

- **SPA + BFF host:** ayrı bir ASP.NET Core host'u confidential client olarak (`Identity:Clients`'ta `ClientSecret` ve
  `RedirectUris`) OIDC ile oturum açar, cookie tutar ve API çağrılarını access token'ı ekleyerek API'ye iletir (YARP).
- **Server-rendered UI** (Blazor Web App, Razor Pages): API'yi sunucu tarafından çağırır; tarayıcı token görmez.
- **Yalnızca API:** mobil ya da masaüstü uygulamalar Authorization Code + PKCE ile public client olabilir.

### Migration'ların dağıtımı

- Üretilen CI varsayılan dala her push'ta context başına bir **migration bundle** üretir (`migration-bundles`
  artifact'i, 7 gün). Dağıtımda, uygulama sürümünden önce tek seferlik bir iş olarak, şema yetkili ayrı bir hesapla
  çalıştırılır: `ASPNETCORE_ENVIRONMENT=Production ./efbundle --connection "$DEPLOYMENT_CONNECTION_STRING"`. Bundle'lar
  framework-dependent'tır (`linux-x64`); runtime'ı olmayan bir ortam için CI'da `--self-contained` ekleyin.
- SQL'in gözden geçirilmesi gerekiyorsa script: `dotnet ef migrations script --idempotent --project src/Api/<Ad>.Api --startup-project src/Api/<Ad>.Api --context <Context> -o <ad>.sql`.
- `Database:ApplyMigrations=true` (açılışta uygula) yalnızca Development ya da tek örnekli basit kurulumlar içindir: her
  replika migration denemesine girer ve uygulamanın hesabı şema yetkisi ister.
- Her context kendi şemasında kendi `__EFMigrationsHistory` tablosunu tutar; bundle'lar birbirinden bağımsızdır.

### Güncelleme

`Directory.Packages.props`'taki `NovaCoreVersion`'ı değiştirin: bütün `BMD.NovaCore.*` paketleri aynı sürümde kalır.
Önce [CHANGELOG](CHANGELOG.md)'u okuyun; 0.x sürümlerinde minor sürüm kırıcı değişiklik içerebilir. Şablonun ürettiği
kod güncellemeyle değişmez; yeni bir şablon özelliğini istiyorsanız yeni sürümle bir proje üretip farkı alın.

---

## Bu Repoda Çalışmak

Bu bölüm NovaCore'un kendisini (paketler, referans Api host'u, Catalog ve Payments modülleri) geliştirmek içindir.

Gereksinim: **.NET 10 SDK**, tam olarak `global.json`'daki sürüm (10.0.405; `rollForward: disable`, lock dosyaları için),
**SQL Server** (yerel instance, Windows auth — bkz. `appsettings.json`; Api host'u SQL Server seçer).

```bash
# 1) Bağımlılıkları derle + test et (veritabanı kurulumu GEREKMEZ: testler SQLite kullanır, SQL Server ve PostgreSQL
#    katmanları Docker'da koşar)
dotnet build
dotnet test

# 2) Migration'ları uygula (context başına ayrı şema: catalog / payments / identity / tenancy)
dotnet tool restore
for context in CatalogDbContext PaymentsDbContext IdentityServerDbContext MultiTenancyDbContext; do
  dotnet ef database update --project src/Api/NovaCore.Api --startup-project src/Api/NovaCore.Api --context "$context"
done

# 3) İlk admin + roller + izinler için seed (parolayı user-secrets ile ver — repoya YAZMA). Admin izinleri, admin
#    parolayla girip 2FA'yı açınca gelir: POST /api/v1/auth/2fa/setup, sonra /2fa/enable (parola + authenticator kodu)
dotnet user-secrets --project src/Api/NovaCore.Api set "Identity:Seed:AdminPassword" "Admin!Passw0rd-2026"

# 4) Çalıştır: https profili. Host kendi kimlik sağlayıcısıdır; Development'ta Jwt:Authority = https://localhost:5443
Identity__Seed__SeedOnStartup=true dotnet run --project src/Api/NovaCore.Api --launch-profile https
```

Açılınca tarayıcı **Scalar API arayüzünü** (`/scalar/v1`) açar. Bağlantı dizesi (varsayılan):
`Server=localhost;Database=NovaCore;Trusted_Connection=True;TrustServerCertificate=True;Encrypt=True;`

| Uç nokta | Açıklama |
|---|---|
| `GET /health` | Readiness: tüm health check'ler, her modülün DB bağlantısı dahil (yalnızca Development) |
| `GET /alive` | Liveness: yalnızca "live" etiketli (yalnızca Development) |
| `GET /openapi/v1.json` | OpenAPI 3.1 dokümanı (yalnızca Development) |
| `/scalar/v1` | Scalar API arayüzü (yalnızca Development) |
| `/connect/authorize` · `token` · `revoke` · `endsession` | OpenID Connect sağlayıcı: Authorization Code + PKCE, refresh, client credentials (bkz. [Güvenlik](#güvenlik--yetkilendirme)) |
| `/account/login` · `forgot-password` | Sağlayıcının giriş sayfası (gerekirse 2FA adımı) ve parola sıfırlama |
| `/api/v1/auth/register` · `confirm-email` · `resend-confirmation-email` · `me` · `change-password` · `logout-all` | Hesap API'si |
| `/api/v1/auth/session/antiforgery` · `login` · `login/2fa` · `logout` | Kendi giriş ekranının JSON uçları (bkz. [Kendi giriş ekranı](#kendi-giriş-ekranı)) |
| `/api/v1/auth/2fa/*` | TOTP iki-faktör (setup/enable/disable) |
| `/api/v1/admin/*` | Kullanıcı/rol/izin yönetimi (permission korumalı) |
| `/api/v1/products` | Catalog modülü (CRUD, permission korumalı) |
| `/api/v1/payments` | Payments modülü (Catalog'a contract ve event'lerle bağlı). Ödeme oluşturanındır (`OwnerId` = token'ın `sub`'ı); `GET` çağıranın kendi ödemelerini, `payments:read-all` ile hepsini listeler; `/{id}` tek ödemeyi verir (başkasınınki 404) |

> SQL Server olmadan da uygulama açılır ve `/openapi`, validation/401 kapıları çalışır. `/health` bu durumda
> `Unhealthy` (503) döner, çünkü modül veritabanlarına ulaşamaz. DB'ye dokunan endpoint'ler düzgün bir
> **RFC 9457 ProblemDetails** ile yanıt verir.
>
> `/health` ve `/alive` yalnızca Development'ta map'lenir (DECISIONS D-022). Diğer ortamlarda `app.UseCoreProbes()`
> (`UseCoreWeb`'den önce) ikisini yalnız `HealthChecks:ProbePort`'taki yönetim portunda, giriş istemeden cevaplar; ayar
> boşsa hiçbir şey açmaz. Kontrol bağlantının yerel portuyladır: istemci onu Host header'ı gibi seçemez. Host o portu da
> dinlemeli, port küme dışına açılmamalıdır; `AllowedHosts` daraltılmışsa probe izinli bir `Host` başlığı yollar (yoksa 400). Bir modül veritabanı 5 saniyede cevap vermezse `/health` `Unhealthy` döner.

Şablondan yeni proje açmak için bkz. [Yeni Proje (Tüketici Rehberi)](#yeni-proje-tüketici-rehberi). Şablonu bu
repodan denemek: `bash eng/template-smoke.sh` (bütün paketleri yerel bir feed'e pack eder, kimlik, veritabanı ve çok
kiracılılık seçeneklerinin sekiz bileşimiyle proje üretip derler ve test eder).

### CI, tedarik zinciri ve güvenlik taramaları

Repo public'tir (DECISIONS D-042). Kararlar D-048, D-051 ve D-052'de; kaynaklar `docs/plan/RESEARCH.md` R-094…R-098'de.
`ci.yml` push ve pull request dışında her pazartesi 04:23 UTC'de de koşar (üretilen projeninki de): iki push arasında
yayımlanan bir güvenlik uyarısı böylece fark edilir. Haftalık koşuda `api-contract`, `package-validation`, `secret-scan`
ve `sonar` atlanır.

| Ne | Nerede | Not |
|---|---|---|
| Build, format, test, migration kontrolü, açık paket kontrolü | `ci.yml` → `build-and-test` | Restore `--locked-mode` ile; ardından lisans kapısı (`eng/check-licenses.sh`). Build'den sonra `dotnet format --verify-no-changes`. Testler coverage'la koşar: satır ve dal kapsamı `eng/coverage-baseline.txt`'in altına düşerse kırmızı (`eng/check-coverage.sh`, D-060); mimari testler ayrı adımda, coverage'sız |
| API sözleşmesi | `ci.yml` → `api-contract` | Commit'li `docs/openapi/v1.json` main'dekiyle karşılaştırılır; kırıcı değişiklik `eng/openapi-breaking-accepted.txt`'te kabul edilmediyse kırmızı (oasdiff, `eng/check-openapi.sh`); belgeyi `OpenApiContractTests` güncel tutar |
| Paket doğrulaması | `ci.yml` → `package-validation` | Kütüphane paketleri `release.yml`'deki gibi pack edilir ve son yayımlanan sürümle (baseline) karşılaştırılır: ikili kırıcı değişiklik pack'i kırar. Baseline paketleri nuget.org'dan token'sız iner; Dependabot ve fork PR'larında da koşar |
| Şablonun tüketici smoke testi | `ci.yml` → `template-smoke` | Üretilen projelerin workflow'ları da lint'lenir |
| Secret taraması | `ci.yml` → `secret-scan` | Betterleaks 1.9.0, bütün geçmiş, `.betterleaks.toml` |
| Workflow denetimi | `ci.yml` → `workflow-lint` | actionlint + zizmor, digest'e sabit imajlarla (`eng/lint-workflows.sh`) |
| Statik analiz | `codeql.yml` | C#, manual build (kaynak üreteçlerinin kodu da analiz edilir); uyarılar Security sekmesinde |
| SonarQube Cloud | `ci.yml` → `sonar` | Yalnız push'ta (fork ve Dependabot koşularında secret yok); tarayıcı job'da kurulur, NuGet referansı yoktur (D-045); `build-and-test`'in coverage'ını alır. `SONAR_TOKEN` secret'ı ister |
| Kullanılmayan kod | `unused-code.yml` | Haftalık ve elle: Roslynator, referansı olmayan internal/private tip, alan ve sabitler (`eng/find-unused.sh`, D-066) |
| Mutation testi | `mutation.yml` | Haftalık ve elle: Stryker.NET, `NovaCore.Abstractions` ve modüllerin `Domain/` kodu, `NovaCore.Domain.Tests`'e karşı; skor job özetinde, raporlar artifact (`eng/mutation.sh`, D-063) |
| Tedarik zinciri puanı | `scorecard.yml` | OpenSSF Scorecard, main'e push'ta ve haftalık |
| Dinamik tarama (DAST) | `dast.yml` | Haftalık ve elle: runner'da atılabilir bir Api örneği (Development, SQL Server container'ı, geliştirme sertifikası) ve `eng/dast.sh`: Schemathesis OpenAPI belgesini ve `eng/dast/protocol-openapi.yaml`'daki `/connect/*`, `/account/*` uçlarını, ZAP API scan belgeyi, ZAP baseline giriş sayfasını tarar; imajlar digest'e sabit. Token, yalnız `eng/dast/dast.env`'de tanımlı, okuma izinli `dast` client'ının (`client_credentials`); secret koşu anında üretilir. Şimdilik rapor: bulgu job'u kırmızı yapmaz, taramanın koşamaması yapar; özet job özetinde, raporlar ve host logu artifact (D-044, F6e.2) |
| Güncellemeler | `.github/dependabot.yml` | NuGet, action'lar, SDK, compose imajları; 7 gün bekleme |
| Yayın | `release.yml` | `build` ve `publish` ayrı job'lar; `publish` `release` environment'ında onay bekler |

```bash
# Paket grafiği lock dosyalarındadır (Api, modüller, test). Bir paket sürümünü değiştirince lock dosyalarını yenileyin:
dotnet restore NovaCore.slnx --force-evaluate
dotnet restore NovaCore.slnx --locked-mode          # CI'ın yaptığı kontrol

bash eng/check-licenses.sh                           # her paket MIT/Apache-2.0; istisnalar: Microsoft, Polly.* (geçişli, D-052), Npgsql ve Npgsql.EntityFrameworkCore.PostgreSQL (D-072)
bash eng/check-coverage.sh [--update]                # testler coverage'la, baseline'a karşı (önce Release build; Docker gerekir)
bash eng/check-openapi.sh                            # docs/openapi/v1.json'da main'e göre kırıcı değişiklik (oasdiff, Docker)
bash eng/mutation.sh                                 # Stryker.NET mutation raporu, ~2 dk (StrykerOutput/)
bash eng/lint-workflows.sh                           # Docker gerekir; GH_TOKEN varsa zizmor online denetimleri de yapar
dotnet format NovaCore.slnx                          # CI'ın format kontrolünün bulduklarını düzeltir
bash eng/find-unused.sh                              # kullanılmayan internal/private tipler, alanlar, sabitler (Roslynator)

# Opt-in: staged değişiklikler commit'ten önce taranır (Betterleaks 1.9.0 PATH'te olmalı)
git config core.hooksPath .githooks
```

- **Action'lar** tam commit SHA'sına sabittir (`uses: actions/checkout@<sha> # v7.0.1`). Şablonun workflow'u
  `#if` satırları yüzünden Dependabot'un okuyabileceği bir YAML değil. `WorkflowPinTests`, şablondaki SHA'ların repo'yla
  aynı olduğunu doğrular; Dependabot repo'yu güncelleyince test, şablon da güncellenene kadar kırmızı kalır.
- **Test kimlik bilgileri** `.betterleaks.toml`'da değer listesiyle muaf tutulur: değer tam eşleşmeli ve `tests/` altında
  olmalı. Yeni bir test değeri bu listeye eklenir; yol bazlı muafiyet yoktur. Tek istisna plan notlarında alıntılanan
  F6a.5 test token'ı: yalnız bu değer, yalnız `docs/plan/PROGRESS.md` ve `docs/plan/PROGRESS-ARSIV.md`'de.
- **Repo ayarları:** secret scanning ve push protection açık, Dependabot uyarıları ve güvenlik güncellemeleri açık.
  `main`'de force push ve silme kapalı. `v*` tag'lerini yalnızca admin oluşturur, taşır, siler.
- **Yayınlanan paketin doğrulanması:** her `.nupkg`, `.snupkg` ve SBOM (`*.cdx.json`, workflow artifact'inde) imzalı
  build provenance taşır:
  ```bash
  gh attestation verify BMD.NovaCore.AspNetCore.<sürüm>.nupkg --repo alimuhammedak/NovaCore
  ```
- `docker-compose*.yml` servisleri yalnızca `127.0.0.1`'de dinler, imajlar tag + digest ile sabittir.

### Analizörler

Her build analizörleri uyarılar hata sayılarak çalıştırır (`TreatWarningsAsErrors`); kararlar DECISIONS D-064…D-066'da,
ölçümler RESEARCH R-117…R-119'da.

| Ne | Nerede | Not |
|---|---|---|
| .NET analizörleri | `Directory.Build.props` | `latest-recommended`; Security, Reliability, Performance ve Usage'da bütün kurallar (`AnalysisLevel<Kategori>=latest-all`, taint analizi dahil). `AnalysisMode<Kategori>` bileşik `AnalysisLevel`'ın yanında yok sayılır |
| Ölü kod ve metrikler | `.editorconfig` | IDE0051/52/59/60 her yerde, IDE0005 paketlerde (XML belgesi üretenler); CA1502/1505/1506 Microsoft'un eşikleriyle |
| Yasak API'ler | `src/BannedSymbols*.txt` | BannedApiAnalyzers, `src/` altında: statik saatler (D-021'in istisnası olan `NovaCore.Abstractions` hariç), `Console`, `Environment.Exit`, `BuildServiceProvider`, `HttpClient` kurucuları |
| Meziantou.Analyzer | `Directory.Packages.props` (`GlobalPackageReference`) | Varsayılan önemler; kapalı (kullanıcı onayı, Q-50): MA0048, MA0004 (CA2007'nin kapalı olduğu yerlerde), MA0051 (migration'larda) |
| Format | CI | `dotnet format --verify-no-changes`; `.editorconfig` satır sonu belirlemez, `.gitattributes` `* text=auto` |

Bastırmalar yalnızca Microsoft'un o kural için "When to suppress" izniyle ya da kullanıcı onayıyla yapılır (Y-46):
CA2007 uygulama kodunda ve yalnız ASP.NET Core'da koşan iki pakette kapalıdır (diğer paketlerde açık;
`NovaCore.EntityFrameworkCore` `ConfigureAwait(false)` çağırır); CA1812 kapalıdır (DI'ın oluşturduğu sınıfları raporluyor,
ölü tipleri haftalık Roslynator raporu yakalar); CA1506 üç composition root ve protokol akışında gerekçeli
`[SuppressMessage]` taşır.

Claude Code'da düzenlemeden hemen sonra derleyici ve analizör bulgularını görmek için `csharp-lsp` eklentisi
(`claude-plugins-official`) önerilir: `dotnet tool install --global csharp-ls` (0.28.0+, `.slnx` ve .NET 10) ve
eklentiyi `/plugin` ile etkinleştirin.

---

## Mimari

**Hibrit:** makro seviyede **modüler monolit**, mikro seviyede **vertical slice**, altta ince bir
**paylaşılan çekirdek**. Karmaşık bir modül gerekirse o modül kendi içinde Clean/DDD katmanlaması
kullanabilir — diğerleri etkilenmez.

```
Api (ince host / composition root) ──►  eklentiler: NovaCore.Serilog / .OpenTelemetry / .Scalar /
        │  referans                      .Identity.OpenIddict / .MultiTenancy
        │                                (yalnız çekirdek paketlere bağlanır, başka eklentiye asla)
        ▼
Modules.*  ──(yalnızca Contracts üzerinden)──►  diğer Modules.*
        │
        ▼
NovaCore.AspNetCore        NovaCore.EntityFrameworkCore     (çekirdek: yalnızca Microsoft paketleri;
        │                           │                        ikisi birbirine bağlanmaz)
        └─────────────┬─────────────┘
                      ▼
           NovaCore.Abstractions (yalnızca BCL)
                      │
                      ▼
.NET 10 BCL / ASP.NET Core / EF Core
```

**Bağımlılık kuralları**
- `NovaCore.Abstractions` hiçbir framework'e bağlı değildir (yalnızca BCL).
- Çekirdek paketler (`NovaCore.Abstractions`, `NovaCore.AspNetCore`, `NovaCore.EntityFrameworkCore`) yalnızca
  Microsoft paketlerine bağlanır. AspNetCore ile EntityFrameworkCore birbirine bağlanmaz; eklentiler yalnız çekirdek
  paketlere bağlanır, başka bir eklentiye asla (`NovaCore.MultiTenancy` ikisine de: kurum çözümü AspNetCore'da, kurum
  verisinin silinmesi EntityFrameworkCore'da). Bu kurallar **mimari testlerle** zorlanır (`ModularityTests`,
  `PackageDependencyTests`).
- Modüller **birbirine doğrudan referans vermez**; yalnızca bir modülün `*.Contracts` projesine bağlanır.
  Bu da bir mimari test ile zorlanır.
- `BuildingBlocks` hiçbir modüle bağlı değildir.

### Çekirdek (her projede ortak) vs Proje (her projeye özel)
| Çekirdek (BuildingBlocks) | Projeye özel (Modules / Api) |
|---|---|
| `Result<T>`, `Error`, `PagedList<T>` | Domain entity'leri (Product, Payment...) |
| Global exception handling + ProblemDetails | İş modülleri ve endpoint'leri |
| `IModule` + açık kayıt (`AddModule<TModule>()`) | DbContext'ler; veritabanı seçimi ve migration'lar (host'ta) |
| HybridCache kaydı ve varsayılan süre (`AddCoreCaching`) | İş kuralları, request validation kuralları |
| Health + resilient HttpClient (`AddCoreDefaults`; POST ve PATCH tekrar denenmez); Serilog ve OpenTelemetry eklentileri | Modüle özel konfigürasyon |
| OpenAPI (+ Scalar eklentisi), rate limiting, CORS | |
| JWT bearer auth (`Jwt:Authority`) + permission-based authz altyapısı | Kimlik sağlayıcının store'u ve migration'ları (host'ta) |
| Kimlik sağlayıcı eklentisi (`NovaCore.Identity.OpenIddict`) | Client'lar, seed yöneticisi, üretim sertifikaları |
| Auditing interceptor, transactional outbox ve dispatcher'ı; modül context'lerine host'un veritabanı (`AddModuleDatabase`) | |
| Kurum izolasyonu (`ITenantEntity`, adlı filtre, yazma koruması), `RequireTenant()`; çok kiracılılık eklentisi (`NovaCore.MultiTenancy`: kurumlar, üyelik, roller, yaşam döngüsü, silme) | Kurum rolleri (`MultiTenancy:Roles`), kurum açma ve davet uçları, saklama süresi, isteğe bağlı RLS |

---

## Proje Ağacı

```
NovaCore.slnx
├── Directory.Build.props          # tüm projeler: net10.0, nullable, analyzer'lar, TreatWarningsAsErrors, VersionPrefix
├── Directory.Build.targets        # IsPackable projeler: paket metadata'sı, README, PublicAPI dosyaları, doc/analyzer korumaları
├── Directory.Packages.props       # merkezî paket sürümleri (CPM)
├── docker-compose.yml             # opsiyonel SQL Server + PostgreSQL + Seq + Jaeger (imaj sürümleri pinli)
├── docker-compose.keycloak.yml    # opsiyonel harici IdP: Keycloak + örnek realm (deploy/keycloak/)
├── .env.example                   # compose parolaları için şablon (.env git-ignored)
├── eng/template-smoke.sh          # şablonu paketlerden kurup her kimlik, veritabanı ve çok kiracılılık seçeneğiyle build/test eden smoke testi
│
├── src/
│   ├── BuildingBlocks/
│   │   ├── NovaCore.Abstractions/        # Result, PagedList, Entity, IDomainEvent/DomainEvent, ICurrentUser (yalnızca BCL)
│   │   ├── NovaCore.AspNetCore/          # IModule + AddModule<T>, AddCoreDefaults/AddCoreWeb, ProblemDetails, Result→HTTP, JWT, authz, OpenAPI, HybridCache
│   │   ├── NovaCore.EntityFrameworkCore/ # AddModuleDatabase, AddModuleDbContext, AddCorePersistence: auditing, startup migration, outbox + dispatcher
│   │   ├── NovaCore.Serilog/             # eklenti: AddCoreLogging (Console + opsiyonel Seq)
│   │   ├── NovaCore.OpenTelemetry/       # eklenti: AddCoreObservability (logs + metrics + tracing, OTLP)
│   │   ├── NovaCore.Scalar/              # eklenti: MapCoreScalar (Scalar UI, yalnızca Development)
│   │   ├── NovaCore.Identity.OpenIddict/ # eklenti: AddCoreIdentityServer/MapCoreIdentityServer (OIDC sağlayıcı: Identity + OpenIddict)
│   │   └── NovaCore.MultiTenancy/        # eklenti: kurumlar ve üyelikler, kurumu route'tan ve üyelikten çözme
│   │
│   ├── Modules/
│   │   ├── Catalog/
│   │   │   ├── NovaCore.Modules.Catalog.Contracts/  # IProductCatalog + ProductInfo, StockReserved/StockReservationFailed (dışa açılan tek yüzey)
│   │   │   └── NovaCore.Modules.Catalog/            # CatalogModule, Domain, Features/, Infrastructure/ (schema: catalog)
│   │   └── Payments/
│   │       ├── NovaCore.Modules.Payments.Contracts/ # PaymentCreated (Catalog'un tepki verdiği event)
│   │       └── NovaCore.Modules.Payments/           # PaymentsModule (schema: payments) — Catalog'a Contracts ile bağlı
│   │
│   ├── Api/
│   │   └── NovaCore.Api/           # Program.cs: composition root, her şeyi açıkça ekler; veritabanını seçer (SQL Server)
│   │       ├── Catalog/ Payments/  # modüllerin SQL Server migration'ları + design-time factory'leri
│   │       ├── Identity/           # kimlik sağlayıcının migration'ları + design-time factory (schema: identity)
│   │       └── MultiTenancy/       # kurumların ve üyeliklerin migration'ları + design-time factory (schema: tenancy)
│   │
│   └── Templates/
│       └── NovaCore.Templates/     # `dotnet new novacore` şablon paketi (BMD.NovaCore.Templates); şablon content/novacore'da
│
└── tests/
    ├── NovaCore.Domain.Tests/      # domain ve NovaCore.Abstractions unit testleri; mutation testi bunlara karşı koşar
    └── NovaCore.Api.Tests/         # unit + integration (WebApplicationFactory) + architecture testleri;
                                    # SqlServer/ ve PostgreSql/: gerçek veritabanı katmanları (PostgreSQL migration'ları dahil)
```

### `Program.cs` — tüm host
```csharp
var builder = WebApplication.CreateBuilder(args);

// Eklentiler (üçüncü taraf paketler)
builder.AddCoreLogging();                          // Serilog: Console + opsiyonel Seq
builder.AddCoreObservability(typeof(Program).Assembly); // OpenTelemetry metrics + tracing, service.version uygulamanın; OTLP yalnızca konfigüre ise

// Çekirdek
builder.AddCoreDefaults();                         // health + resilient HttpClients
builder.AddCoreWeb();                              // ProblemDetails, OpenAPI, JWT auth, rate limit, CORS
builder.AddCorePersistence();                      // audit interceptor, domain event'ler + outbox dispatcher, opt-in startup migration

// Bütün modül context'lerinin veritabanı, yalnızca burada seçilir; migration'ları da host'ta
builder.Services.AddModuleDatabase((services, db) => db.UseSqlServer(/* bağlantı, MigrationsAssembly, retry */));

// Kimlik sağlayıcı (eklenti): Jwt:Authority'nin gösterdiği token'ları üretir; store'u host'un veritabanında
builder.AddCoreIdentityServer();
builder.Services.AddModuleDbContext<IdentityServerDbContext>(IdentityServerDbContext.Schema, (_, _) => { });

// Çok kiracılılık (eklenti): kurumlar ve üyelikler; store'u host'un veritabanında
builder.AddCoreMultiTenancy();
builder.Services.AddModuleDbContext<MultiTenancyDbContext>(MultiTenancyDbContext.Schema, (_, _) => { });

// Modüller: açık kayıt; endpoint'ler bu sırayla bağlanır
builder.AddModule<CatalogModule>();
builder.AddModule<PaymentsModule>();

var app = builder.Build();

app.UseSerilogRequestLogging();                    // istek başına bir log satırı
app.UseCoreProbes();                               // /health, /alive yalnız HealthChecks:ProbePort'ta (boşsa kapalı)
app.UseCoreWeb();                                  // security headers, exception handling, auth, rate limiter, OpenAPI (Development)
app.MapCoreScalar();                               // Scalar UI (Development)
app.MapCoreIdentityServer();                       // /connect/*, giriş sayfası, /api/v1/auth/*, /api/v1/admin/*
app.MapModules();                                  // modüllerin endpoint'leri
app.MapDefaultEndpoints();                         // /health, /alive (Development)

await app.RunAsync();
```

---

## Yeni Modül Ekleme

"Ödeme modülü ekleme" senaryosu tam olarak şöyle: **yeni proje + `IModule` + Api referansı + `Program.cs`'te bir
satır.** Modüller assembly taranarak bulunmaz; host her modülü `builder.AddModule<TModule>()` ile açıkça ekler.

1. `dotnet new classlib -o src/Modules/Orders/NovaCore.Modules.Orders`. Bu repoda isim `NovaCore.Modules.` ile
   başlamalı (mimari testler modülleri bu önekle bulur); şablondan üretilen projede `<Ad>.Modules.Orders`.
2. `NovaCore.AspNetCore` ve `NovaCore.EntityFrameworkCore`'a referans ver (üretilen projede paket referansı:
   `BMD.NovaCore.AspNetCore`, `BMD.NovaCore.EntityFrameworkCore`; şablonun `Todos` modülünün csproj'u örnektir).
   Validation için paket gerekmez, ASP.NET Core framework'ü getiriyor.
3. `IModule` implement et:

```csharp
public sealed class OrdersModule : IModule
{
    public string Name => "Orders";

    public IServiceCollection AddModule(IServiceCollection services, IConfiguration configuration)
    {
        // Veritabanını host seçer (AddModuleDatabase); modül şemasını verir. Audit damgası ve outbox kendiliğinden gelir.
        services.AddModuleDbContext<OrdersDbContext>(OrdersDbContext.Schema, (_, _) => { });
        services.AddValidation();   // .NET 10 validation; generator yalnızca bu çağrının assembly'sini kapsar
        return services;
    }

    public IEndpointRouteBuilder MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/v1/orders").WithTags("Orders");
        CreateOrder.Map(group);
        return endpoints;
    }
}
```
4. `NovaCore.Api`'ye proje referansı ekle ve `Program.cs`'e `builder.AddModule<OrdersModule>();` yaz.
5. Migration'lar host'ta: Api'ye bir design-time factory ekle (`Catalog/CatalogDbContextFactory.cs` gibi, ortak
   `DesignTimeDatabase`'le) ve ilk migration'ı üret:
   `dotnet ef migrations add Initial --project src/Api/NovaCore.Api --startup-project src/Api/NovaCore.Api --context OrdersDbContext --output-dir Orders/Migrations`.
   Bu repoda PostgreSQL test katmanının setine de bir migration gerekir (bkz. [Veritabanı & Migration](#veritabanı--migration)).

### Bir özelliğin (feature) anatomisi — Vertical Slice
Her özellik tek dosya: request (validation attribute'larıyla) + response + route + handler bir arada. Mediator yok;
handler bağımlılıklarını doğrudan minimal-API DI'dan alır. Örnek: [`CreateProduct.cs`](src/Modules/Catalog/NovaCore.Modules.Catalog/Features/CreateProduct.cs).

Handler'ın dönüş tipi yanıt sözleşmesidir: `Task<Results<Ok<ProductDto>, ProblemHttpResult>>` gibi bir union.
`result.ToHttpResult()` bu union'ı üretir (`Result` → `NoContent`, `Result<T>` → `Ok<T>`, özel başarı için
`ToHttpResult(value => TypedResults.Created(...))`). Başarı yanıtını OpenAPI belgesine union'ın kendisi yazar, bu yüzden
`.Produces<T>()` yazılmaz; derleyici de bildirilmeyen bir yanıtı reddeder. Hata durum kodları `.ProducesProblem(404)`
ile bildirilir, çünkü ProblemDetails'in durumu çalışma anında belli olur. `EndpointContractTests` OpenAPI'de görünen hiçbir
handler'ın düz `IResult` dönmediğini doğrular.

Validation, .NET 10'un yerleşik Minimal API validation'ıdır. Kurallar request record'unun özelliklerindeki
DataAnnotations'tır (`[property: Required, MaxLength(200)] string Name`). `property:` hedefi şart: OpenAPI belgesi
attribute'u yalnız özellikte okur (`maxLength`, `minLength`, `minimum`), parametredeki attribute şemaya girmez (S-16).
PostgreSQL metinde NUL (U+0000) saklayamaz ve 500'e yol açar; veritabanına giden metin alanı onu `[RegularExpression]` ile
reddeder (`ProductConfiguration.TextPattern`). Hazır bir attribute'un ifade edemediği kural, tek bir
değer için özel bir `ValidationAttribute`'tur (ör. `CreatePayment`'taki `NotEmpty`), birden çok özellik için
`IValidatableObject`'tir. Geçersiz istek handler'a ulaşmadan 400 validation ProblemDetails alır (`errors` alan adına
göre). Modül `services.AddValidation()` çağırmazsa hiçbir şey doğrulanmaz ve bir hata da oluşmaz. Bu yüzden
`ValidationTests` her validation'lı endpoint'i sabitler.

---

## Modüller Arası İletişim

**Kural:** doğrudan DbContext/tablo erişimi YASAK. İletişim ya **public contract interface** (in-process
metot çağrısı) ya da **domain event** ile olur.

Örnek: Payments → Catalog. Payments yalnızca `NovaCore.Modules.Catalog.Contracts` projesine bağlıdır,
Catalog modülünün kendisine değil. `CreatePayment`, ürünü `IProductCatalog` üzerinden doğrular ve fiyatlar:

```csharp
var product = await catalog.GetProductAsync(request.ProductId, ct);  // in-process, DB sınırını aşmadan
if (product is null)                  return Result.Failure<Response>(Error.NotFound(...));
if (!product.IsActive)                return Result.Failure<Response>(Error.Validation(...));
if (product.Stock < request.Quantity) return Result.Failure<Response>(Error.Conflict(...));
```

Bu, ileride bir modülü mikroservise ayırmayı ucuz tutar: contract aynı kalır, çağrı in-process'ten
HTTP/mesaj kuyruğuna döner.

**Stok rezervasyonu: iki yönlü event akışı.** Stoğu düşmek iki modülün ayrı DbContext'lerine yazmak demek ve bu
context'ler ortak bir transaction paylaşmaz. Bu yüzden ödeme ile stok, outbox üzerinden event'lerle tutarlı tutulur
(DECISIONS D-034):

1. `CreatePayment` yukarıdaki kontrolleri yapar ve ödemeyi **Pending** olarak kaydeder. `Payment`'ın raise ettiği
   `PaymentCreated` (`NovaCore.Modules.Payments.Contracts`) aynı transaction'da outbox'a yazılır. Yanıt 201 + `Pending`.
2. Catalog'un `ReserveStockForPayment` handler'ı stoğu `Product.RemoveStock` ile düşer ya da talebi reddeder (ürün
   yok, aktif değil ya da stok yetmiyor). Cevap, ödemenin id'siyle anahtarlanan bir `StockReservation` kaydıdır. Bu
   kayıt, stok değişikliği ve cevap event'i (`StockReserved` / `StockReservationFailed`, `Catalog.Contracts`) tek
   `SaveChanges`'te yazılır. Aynı talep ikinci kez teslim edilirse kaydı bulur ve hiçbir şey yapmaz.
3. Payments'ın `SettlePayment` handler'ı ödemeyi **Completed** ya da **Failed** yapar. Ödeme yalnızca bir kez
   sonuçlanır; aynı cevap tekrar gelirse değişiklik olmaz.

Stoğu kesinleştiren kontrol rezervasyondur; `CreatePayment`'taki kontrol yalnızca yaygın durumlara hızlı cevap verir.
Son birim için gelen iki istek ikisi de 201 alabilir, ama biri sonra Failed olur. Teslimler başarılıysa sonuç iki
dispatcher turu içinde (yaklaşık 10 sn) 201'in `Location`'ında (`GET /api/v1/payments/{id}`) görünür; başarısız her
teslim bir tur daha ekler.

**Idempotency yok:** `POST /api/v1/payments` bir idempotency anahtarı (`Idempotency-Key`) taşımaz; aynı isteği yeniden
gönderen istemci ikinci bir ödeme açar. Payments bir referans modüldür, modüller arası akışı gösterir; gerçek bir
ödeme ucu istemcinin yeniden denemesine karşı bir idempotency anahtarı ister (DECISIONS D-102 (7)).

Stoğa aynı anda yazan iki işlem birbirinin üstüne yazamaz, çünkü `Product.Stock` bir concurrency token'dır. Ürün uç
noktaları (`PUT`/`DELETE`) okuduktan sonra değişmiş bir stokta 409 `product.concurrency_conflict`, okuduktan sonra
silinmiş bir üründe 404 `product.not_found` döner; rezervasyonun teslimi ise düşer ve outbox onu bir sonraki turda
güncel stokla yeniden dener. Bağlantı direnci (`EnableRetryOnFailure`) ilk denemesi uygulanmış bir `DELETE`'i yeniden
oynatırsa o istek de 404 alır: ürün silinmiştir.

### Domain event'ler ve outbox

Bir entity olayı `Raise(new SiparisVerildi(...))` ile kaydeder. Event, `DomainEvent`'ten türeyen bir record'dur.
Kaydeden SaveChanges event'i modülün `outbox_messages` tablosuna aynı transaction içinde yazar (**transactional
outbox**): entity değişikliği ve event ya birlikte kalıcı olur ya hiç olmaz. Bu işi `OutboxInterceptor` yapar;
`AddModuleDbContext` onu her modül context'ine ekler, modül tabloyu `modelBuilder.AddOutbox()` ile map'ler. Entity
event'lerini kayıt başarılı olana kadar tutar: başarısız bir kaydı aynı context'te yeniden denemek her event'i bir kez
yazar, entity'yi yeni bir context'e eklemek de event'leriyle birlikte götürür.

`AddCorePersistence`'ın kaydettiği `OutboxDispatcher` (bir `BackgroundService`) outbox'lardaki event'leri
`IDomainEventHandler<T>`'lere dağıtır:
- açılışta bir tur çalışır, sonra 5 saniyede bir. Önce en eski mesaj alınır, ama hata alan bir mesaj sonraki turda
  daha yenilerinden sonra denenir: sıra garantisi yoktur;
- turu hata veren (veritabanına ulaşılamayan, tablosu eksik) context'i giderek seyrek dener: 10, 20, 40, sonra 60
  saniyede bir. İlk başarılı turda 5 saniyeye döner; diğer context'ler bundan etkilenmez;
- her mesaj için bir DI scope açar; o mesajın handler'ları bu scope'u paylaşır;
- işini bitiren handler'ı `outbox_consumers`'a (processed tablosu, anahtarı mesaj satırının `Id`'si + handler) yazar.
  Hata olursa mesaj sonraki turda yeniden denenir, ama başarılı handler'lar tekrar çalışmaz;
- 10 denemeden sonra mesajı inceleme için outbox'ta bırakır;
- işlenmiş mesajı 7 gün sonra siler; handler kayıtları FK'nin cascade delete'iyle onunla gider. İncelemeye bırakılan
  mesaj silinmez.

Event'leri dağıtmanın tek yolu budur: entity event'lerini outbox'ı atlayıp hemen çalıştıran bir dispatcher yoktur.

Garanti **en az bir kez**dir: bir handler'ın kendi kaydıyla bu işaret arasında süreç ölürse handler bir kez daha
çalışır. Handler'lar bu yüzden idempotent yazılır. Veritabanı başına tek dispatcher varsayılır.

Handler'dan atılan exception'ın tipi ve mesajı mesajın `Error` sütununa (ilk 2000 karakter) ve loga yazılır. Bu
yüzden handler'ın attığı exception kişisel veri (e-posta adresi, ad, adres) değil id taşır.

Handler DI'a açıkça kaydedilir: `services.AddScoped<IDomainEventHandler<PaymentCreated>, ReserveStockForPayment>()`.
Başka bir modülün tepki vereceği event, yayımlayan modülün `*.Contracts` projesinde durur. Durum değiştiren bir
handler, tekrar teslime karşı iş anahtarıyla bir kayıt tutar ve onu değişikliğiyle aynı `SaveChanges`'te yazar
(`StockReservation`). `outbox_consumers` kaydı bunun yerine geçmez, çünkü handler'ın kendi kaydıyla atomik değildir.

---

## Cross-Cutting Concern'ler

| Concern | Yaklaşım (.NET 10) | NovaCore'da |
|---|---|---|
| **Exception handling** | `UseExceptionHandler` + `AddProblemDetails` (RFC 9457), `StatusCodeSelector` | Eşleme middleware'in kendi yedek yolunda: projenin `IExceptionHandler`'ları her zaman önce çalışır. `AppException` → durumu + mesajı, `BadHttpRequestException` → kendi durumu (okunamayan form gövdesi de: `UseCoreWeb` form okuyucusunun `InvalidDataException`'ını 400'lük `BadHttpRequestException`'a çevirir, R-158), `AntiforgeryValidationException` → 400, diğer her şey → 500, mesajsız; yalnızca 500'ler loglanır |
| **Logging** | Serilog (structured) + OTel korelasyon | `AddCoreLogging` (`NovaCore.Serilog` eklentisi) — Console + opsiyonel Seq |
| **Tracing/Metrics/Logs** | OpenTelemetry | `AddCoreObservability` (`NovaCore.OpenTelemetry` eklentisi) — `ILogger` log'ları da (biçimlenmiş mesaj ve scope'larla); OTLP yalnızca endpoint konfigüre ise. Serilog kullanan host'ta log'lar Serilog'dan gider |
| **Caching** | HybridCache (L1 + opsiyonel L2) | `HybridCache` doğrudan enjekte edilir (zaten soyut bir sınıf, sarmalayıcı yok). `AddCoreCaching` varsayılan süreyi `Cache:DefaultExpiration`'dan alır |
| **Validation** | .NET 10 yerleşik validation (`AddValidation`, DataAnnotations) | Her modül `AddModule`'de `services.AddValidation()` çağırır; kurallar request record'unda |
| **Mapping** | Mapperly (source-gen) | `[Mapper]` statik partial sınıflar, EF-translatable `ProjectToDto` |
| **Auth** | JWT doğrulama (`Jwt:Authority`) + OpenIddict/Identity sağlayıcı eklentisi + permission-based | bkz. [Güvenlik & Yetkilendirme](#güvenlik--yetkilendirme) |
| **Auditing** | EF Core `SaveChangesInterceptor` | `AuditableEntityInterceptor` — CreatedBy/ModifiedAt merkezî; yalnız bir owned entity değişse de sahibi damgalanır |
| **Domain event'ler** | Transactional outbox + `BackgroundService` | `OutboxInterceptor` aynı transaction'da yazar, `OutboxDispatcher` en az bir kez dağıtır (bkz. [Modüller Arası İletişim](#modüller-arası-iletişim)) |
| **Rate limiting** | Yerleşik `AddRateLimiter` | İstemci (IPv4 adresi ya da IPv6 /64) bazlı fixed-window + `"strict"` adlı policy; e-posta gönderen anonim uçlarda alıcı adresi başına ayrıca bir sınır (`Identity:EmailLimit`); ikisinin 429'u da `Retry-After` taşır |
| **Health** | Yerleşik Health Checks + `AddDbContextCheck` | `/health` (her modül DB'si, "ready" etiketi) + `/alive`, yalnızca Development |
| **API docs** | `Microsoft.AspNetCore.OpenApi` + Scalar | Bearer security scheme transformer ile; Scalar UI `NovaCore.Scalar` eklentisinde (`MapCoreScalar`) |
| **Modül kaydı** | Açık kayıt | `builder.AddModule<TModule>()` (assembly taraması yok) |
| **Result** | Result pattern | Sıfır-bağımlılık `Result<T>` + `ToHttpResult()`, tipli union döner (`Results<Ok<T>, ProblemHttpResult>`) |

`Result<T>` **beklenen** hatalar (NotFound/Validation/Conflict) için; gerçek istisnai durumlar için
exception. Exception'ı akış kontrolü için kullanmaktan kaçınılır.

---

## Güvenlik & Yetkilendirme

İki ayrı parça: **çekirdek token'ı yalnızca doğrular** (`NovaCore.AspNetCore`, D-002), **token'ı bir OpenID Connect
sağlayıcısı üretir**. Api host'u bu sağlayıcıyı kendisi çalıştırır: `NovaCore.Identity.OpenIddict` eklentisi (ASP.NET
Core Identity + OpenIddict, `identity` şeması). Harici bir sağlayıcı (Keycloak, Entra) da aynı çekirdekle kullanılabilir.
Tasarım OWASP cheat sheet'lerine, RFC 9700 (OAuth 2.0 Security BCP) ve Microsoft Learn'e göre sertleştirilmiştir.

### Doğrulama (çekirdek)
- API access token'ı `Jwt:Authority`'ye karşı doğrular; issuer ve imza anahtarları sağlayıcının discovery belgesinden ve
  JWKS'inden gelir. `Jwt:Authority` her ortamda zorunlu, Development dışında `https`.
- Yalnızca asimetrik algoritmalar (RS/PS/ES) kabul edilir, simetrik anahtar yoktur (MS JWT rehberi: *"Asymmetric keys
  should always be used"*). Audience zorunlu, `ClockSkew = 30s`, `MapInboundClaims = false`, prod'da
  `RequireHttpsMetadata = true`.

### Kimlik sağlayıcı (`NovaCore.Identity.OpenIddict`)
- **Akışlar:** Authorization Code + **PKCE (yalnızca S256)**, refresh token, client credentials. Uçlar `/connect/*`;
  tarayıcı girişi `/account/login` (sade HTML, antiforgery, yalnızca yerel ReturnUrl), gerekirse 2FA adımı, parola
  sıfırlama `/account/forgot-password`. Kendi ekranını çizen proje aynı kuralları JSON uçlarıyla kullanır
  (`Identity:SignIn:LoginPath`, `/api/v1/auth/session/*`, kodla şifre yenileme, davet; bkz. "Kendi giriş ekranı").
- **Token'lar:** imzalı JWT access token (RFC 9068; şifresiz, çünkü çekirdek her sağlayıcıyı standart bir resource
  server gibi doğrular), **15 dk**; `sub`, `name`, `email`, `role` claim'leri, **izinler token'a girmez**. Issuer =
  `Jwt:Authority`, `aud` = `Jwt:Audience`.
- **Refresh:** 7 gün, her kullanımda döner (rolling). Kullanılmış bir refresh token OpenIddict'in 30 sn'lik payından
  sonra yeniden gelirse **o authorization ve bütün token'ları iptal edilir** (hırsızlık tespiti); istemci
  `invalid_grant` alır ve `/connect/authorize`'dan yeni bir akış başlatır. Aynı token'la üst üste binen iki yenilemeden
  biri de `invalid_grant` alabilir, oturum sürer: istemci yenilemelerini sıraya koymalıdır. Her refresh'te hesap
  yeniden denetlenir: silinmiş, girişi engellenmiş ya da kilitli kullanıcı yeni token alamaz.
- **Temizlik:** açılışta ve saatte bir, 14 günden eski ve artık kullanılamayan kayıtlar silinir (OpenIddict'in
  `PruneAsync`'i, OpenIddict.Quartz'ın varsayılanları; yeni paket yok): süresi dolmuş, iptal edilmiş ya da kullanılmış
  token'lar ve token'ı kalmamış geçersiz authorization'lar. Geçerli kalıcı authorization kalır.
- **Anahtarlar:** Development'ta geçici (ephemeral) RSA. Diğer ortamlarda host sertifikaları OpenIddict'in kendi
  API'siyle ekler (`services.AddOpenIddict().AddServer(o => o.AddSigningCertificate(...).AddEncryptionCertificate(...))`);
  eksikse uygulama açılmaz. EC anahtarla ES256 da çalışır.
- **Client'lar** `Identity:Clients`'tan gelir: redirect URI'si olan client kullanıcı girişi yapar (public ya da
  secret'lı), olmayan client bir servistir (client credentials, secret zorunlu) ve `Permissions`'ında yazan izinleri
  taşır. Onay ekranı yoktur (birinci taraf client'lar).

### Harici sağlayıcıyla deneme (Keycloak, opsiyonel)
`docker compose -f docker-compose.yml -f docker-compose.keycloak.yml up -d keycloak` örnek `novacore` realm'ini içe
aktarır (`.env`'de `KEYCLOAK_ADMIN_PASSWORD` gerekir, bkz. `.env.example`; admin konsolu `http://localhost:8180/admin`).
Realm'de Scalar için public PKCE client'ı (`novacore-scalar`), `novacore.api` audience'ı ve realm rollerini `role`
claim'ine yazan mapper var; kullanıcı yok. Keycloak'ı Authority yapan bir host `Jwt:Authority =
http://localhost:8180/realms/novacore` (http yalnızca Development'ta) ayarlar, `AddCoreIdentityServer`'ı çağırmaz ve
Keycloak kullanıcıları için bir `IPermissionResolver` kaydeder.

### Hesaplar (authentication)
- **Parola saklama:** Identity PBKDF2-HMAC-SHA256, **600.000 iterasyon** (OWASP Password Storage).
- **Parola politikası:** uzunluk öncelikli — **min 15**, max 128, zorunlu kompozisyon kuralı yok, yaygın parolalar
  reddedilir (NIST SP 800-63B-4; OWASP Authentication: "no composition rules"). Yaygın parola listesi pakette gömülüdür
  (`CommonPasswords.txt`: SecLists xato 1M'in 15–128 karakterlik ilk 3000 parolası, MIT, büyük/küçük harf duyarsız);
  parola hiçbir dış servise gitmez.
- **Brute-force:** hesap kilidi (**5 başarısız → 15 dk**, hatalı 2FA ya da kurtarma kodu da sayılır), giriş sayfası, token ucu ve
  hesap API'sinde rate limiting (`strict`; IPv6 istemci /64'üyle sayılır), bilinmeyen hesap / yanlış parola / kilitli hesap için **tek hata mesajı**.
  Bilinmeyen e-posta ve kilitli hesap da bir parola hash'i doğrular (host'un hasher'ıyla bir kez üretilen sahte hash),
  böylece yanıt süresi hesabın varlığını ya da kilidini ele vermez. Kayıt, parola sıfırlama formu ve onay e-postasını yeniden gönderme e-postayı
  kuyruğa koyup hemen yanıt verir; bir arka plan servisi (`EmailQueue`) host'un `IEmailSender`'ıyla sırayla gönderir.
  Yanıt e-posta sunucusunu beklemediği için süresi de hesabın varlığını ele vermez (OWASP Forgot Password, ASVS 6.3.8).
  Bu uçlar (kayıt, onayı yeniden gönderme, sıfırlama bağlantısı ve kodu) alıcı adresi başına da sınırlıdır
  (`Identity:EmailLimit`, varsayılan saatte 5 istek, istemcinin IP'si ne olursa olsun): adres, hesap aranmadan önce
  sayılır, böylece sınırı aşan her adres hesabı olsun olmasın aynı 429'u alır (`Retry-After` da yalnız o adresin kendi
  istek penceresinden hesaplanır); IP değiştiren biri bir posta kutusunu dolduramaz, sahibinin sıfırlama kodunu tekrar tekrar değiştiremez.
  Kuyruk bellek içindedir: süreç dururken kuyrukta kalan e-posta kaybolur, kullanıcı linki yeniden ister; gönderim
  hatası loglanır, istek etkilenmez. Bir gönderim bir dakikayı aşarsa iptal edilir, loglanır ve sıradaki e-posta gider;
  gönderici aldığı `CancellationToken`'ı posta istemcisine geçirmelidir. Kuyruk doluysa (1000, posta sunucusu takıldığında) istek beklemez: e-posta düşer
  ve loglanır. `change-password`'da yanlış mevcut parola da lockout sayacını artırır; kilitli
  hesapta parola değişmez.
- **Kendi metninle e-posta:** `IEmailSender`'ın `SendAsync(AccountEmail, CancellationToken)` üyesini uygula. `AccountEmail`
  türü (`AccountEmailKind`: `EmailConfirmation`, `PasswordSetup`, `PasswordResetLink`, `PasswordResetCode`, `Invitation`),
  alıcıyı, hazır İngilizce konu ve HTML'i, ayrıca linki (`Link`, düz URL: HTML'e yazarken encode et) ya da kodu (`Code`)
  ayrı verir, davette kurumun adını da (`TenantName`, düz metin: encode et); konu karşılaştırmak ya da HTML'den link ayıklamak gerekmez. Yalnız eski
  `SendAsync(toEmail, subject, htmlBody, ...)` üyesini uygulayan gönderici aynı e-postayı almaya devam eder. Başka bir
  göndericiyi saran gönderici iki üyeyi de uygular. `ToString()` yalnız türü yazar; link, kod ve gövde kimlik bilgisidir,
  loglama.
- **E-posta onayı** zorunlu (dev'de link loglanır; link `Jwt:Authority`'den üretilir, Host başlığından değil),
  **TOTP 2FA** (authenticator app). Her authenticator kodu bir kez geçer (ASVS 6.5.1): 2FA'yı açan kod girişte
  kullanılamaz, aynı kodla yarışan iki istekten biri girer. 2FA adımı `/2fa/enable`'ın verdiği 10 kurtarma kodundan
  birini de kabul eder: her kod bir kez kullanılır, kilitli hesap kodla da giremez, kullanılan kod
  `SECURITY recovery_code_used` (Warning) olarak loglanır. Kurtarma kodları veritabanında düz metin değil, PBKDF2
  hash'i olarak durur (ASVS 6.5.2). Onay linki `resend-confirmation-email` ile yeniden istenir; yalnızca onaylanmamış ve
  şifresi olan hesaba gider, yanıt her adres için aynıdır. Şifresiz hesap (davetle açılmış ya da kaydı tekrarlanmış)
  yalnız şifresi kurulurken onaylanır: `confirm-email` onu onaylamaz, böylece kimse bir daveti kullanılamaz yapamaz.
- **Kabul edilmiş risk, onaysız kaydın kalan yolu:** saldırgan kurbanın adresiyle kendi şifresini seçerek kaydolur;
  kurban kendisi hiç kaydolmadan gelen, istemediği onay e-postasındaki linke tıklarsa hesap saldırganın şifresiyle
  onaylanır. Kurban kendisi de kaydolursa hesabın şifresi silinir ("Kendi giriş ekranı"). Kapatmanın yolu onay anında
  şifre istemek olurdu, bu da her kullanıcının kayıt akışını değiştirir; saldırı kurbanın istemediği bir linke
  tıklamasını gerektirdiği için akış değişmez (DECISIONS D-102 (4)). Kaydı hiç istemeyen proje onu kapatır
  (`Identity:SignIn:AllowRegistration = false`).
- **Parola sıfırlama:** giriş sayfasındaki "Forgot your password?" linki bir e-posta formu açar. Onaylı hesaba
  `/account/reset-password` linki gider (Identity token'ı, 6 saat, tek kullanımlık: sıfırlama security stamp'i
  yeniler). Bilinmeyen ya da onaysız adres aynı sayfayı alır, e-posta gitmez. Sayfa onaysız hesabı yalnız şifresizse
  kabul eder (ikinci kaydın gönderdiği bağlantı, "Kendi giriş ekranı"); şifre kurulunca adres de onaylanır. Yeni parola iki kez girilir; sıfırlama
  bütün refresh token'ları ve authorization'ları iptal eder, otomatik giriş yapmaz (OWASP Forgot Password).
- **Açık kayıt kapatılabilir:** `Identity:SignIn:AllowRegistration = false` kayıt ucunu eşlemez; hesaplar yalnız
  davetle ya da admin API'siyle açılır (kayıt olan her hesap `Identity:Seed:UserPermissions`'ı alır, kayıt açıkken
  bu izinler herkese açıktır). Varsayılan `true`.
- **Seed'siz kayıt:** `User` rolü yoksa (seed kapalı) hesap rolsüz oluşur; admin API'si rolü sonradan atar. Rol varken
  hesap ve rolü tek kayıtta yazılır: rolsüz kalmış hesap olmaz.
- **Refresh ömrü mutlaktır:** refresh token girişten 7 gün sonra biter; her yenileme yeni 7 gün başlatmaz
  (`DisableSlidingRefreshTokenExpiration`).
- **Oturumlar:** parola değişikliği ve "her yerden çıkış" bütün refresh token'ları ve authorization'ları iptal eder ve
  sağlayıcıdaki giriş oturumunu hemen bitirir. Verilmiş access token'lar süreleri dolana kadar (15 dk) geçerlidir.

### Yetkilendirme (authorization) — permission-based
- Roller (Identity) **+ ince taneli izinler**. İzinler `module:resource:action` (ör. `catalog:products:create`).
- **Varsayılan kapalı:** yetki meta verisi olmayan bir uç ve hiçbir uca eşleşmeyen istek kimlik doğrulama ister
  (`FallbackPolicy = RequireAuthenticatedUser`, MS'in "tercih edilen yol" dediği yöntem). `RequirePermission`'ı unutulan
  bir uç böylece herkese açılmaz (OWASP API5). Anonim olması gereken uç bunu `AllowAnonymous()` ile söyler: kimlik
  sağlayıcının `/connect/*` uçları, giriş ve parola sıfırlama sayfaları (`/account/*`), kayıt ve e-posta onayı,
  `/api/v1/auth/session/*`, `/api/v1/auth/password/*` ve `/api/v1/auth/invitations/*`, health uçları, OpenAPI belgesi
  ve Scalar.
  Bir sonucu: anonim istek tanımsız bir yolda 404, anonim bir uçta bile yanlış metotta 405 ve yanlış içerik türünde 415
  yerine 401 alır (framework bu cevapları yetki meta verisi olmayan kendi ucuyla verir).
- `RequirePermissionAttribute` (`AuthorizeAttribute` + `IAuthorizationRequirementData`) kendi `PermissionRequirement`'ını
  taşır, `PermissionAuthorizationHandler` onu denetler. Özel policy provider ya da izin başına bir named policy yok.
  Kullanım: `endpoint.RequirePermission("catalog:products:create")` veya handler'da `[RequirePermission(...)]`.
  Anonim istek 401, izni olmayan istek 403 alır.
- İzinler **sunucu tarafında çözülür**, token'dan okunmaz. Bir `IClaimsTransformation` token'daki `permission`
  claim'lerini atar ve `IPermissionResolver`'ın döndürdüklerini ekler. Kimlik sağlayıcı eklentisi bunları kullanıcının
  rollerinden ve doğrudan izinlerinden, servis client'ları için `Identity:Clients`'tan okur. Sonuç HybridCache'te `sub` + security stamp anahtarıyla
  `Cache:PermissionExpiration` (varsayılan 5 dk) boyunca tutulur: bir rol değişikliği oturum açmış kullanıcıya en geç bu
  sürede yansır, yeni bir security stamp'li token cache'i atlar. Girdiler `sub`'a göre tag'lidir: izni değiştiren kod
  `HybridCache.RemovePermissionsAsync(sub)` ile onları hemen düşürür (bu sunucunun belleği ve dağıtık cache; başka
  sunucuların belleği süre dolunca). Kimlik eklentisinin admin API'si her rol değişikliğinde bunu yapar ve kullanıcının
  refresh token'larını iptal eder. Host'ta bir `IPermissionResolver` kayıtlı değilse
  uygulama açılmaz. Token'daki hiçbir rol izin kontrolünü atlatmaz. Kimlik eklentisinde `Administrator` rolünün üyesi,
modüllerin tanımladığı bütün izinleri sunucuda alır (seed o izni role yazmamış olsa da), 2FA'sı açıksa. Veritabanında doğrudan
rolünden çıkarılan bir admin de izinlerini önbellek süresi dolunca kaybeder. `Administrator` rolünü ya da `identity:*`
izinlerinden birini taşıyan herhangi bir rolü vermek ya da almak `identity:users:manage`'e ek olarak `identity:roles:manage`
ister (yalnızca admin'de var): yoksa `identity:roles:manage` içeren bir rolü kendine veren, oradan `Administrator`'a
geçerdi. 2FA'sı açık son admin rolünü kaybedemez (409).
- **Her modül kendi izinlerini** `IPermissionDefinitionProvider` ile tanımlar; seeder `Administrator` rolüne hepsini,
  `User` rolüne `Identity:Seed:UserPermissions` listesindekileri bağlar (least privilege: isimlendirme kuralı değil,
  host'un seçtiği liste). Listede tanımsız ya da `identity:*` bir izin varsa uygulama açılmaz. İki rolün adı kodda
  `IdentityRoles.Administrator` ve `IdentityRoles.User` sabitleridir.

### Endpoint'ler
| Endpoint | Açıklama |
|---|---|
| `GET·POST /connect/authorize` | Authorization Code + PKCE (oturum yoksa `/account/login`'e yönlendirir) |
| `POST /connect/token` | Code, refresh token (rotation + reuse detection) ve client credentials grant'ları |
| `POST /connect/revoke` · `GET·POST /connect/endsession` | Token iptali / sağlayıcıdan çıkış (oturumlu tarayıcıya önce antiforgery'li bir onay formu sorulur: logout CSRF) |
| `POST /api/v1/auth/register` | Kayıt (anti-enumeration generic yanıt) + onay e-postası |
| `GET /api/v1/auth/confirm-email` | E-posta onayı |
| `POST /api/v1/auth/resend-confirmation-email` | Onay linkini yeniden gönder (yalnızca onaysız hesaba, generic yanıt) |
| `GET·POST /account/forgot-password` · `reset-password` | Parola sıfırlama sayfaları (generic yanıt, link e-postayla) |
| `POST /api/v1/auth/session/logout` | Bu tarayıcının sağlayıcı oturumunu kapat (antiforgery başlığı ister, `204`; token iptal etmez) |
| `POST /api/v1/auth/logout-all` | Tüm oturumları kapat (yeni güvenlik damgası kaydedilemezse `409`: yenileme token'ları iptal edildi ama tarayıcı oturumu açık kalabilir, yeniden dene) |
| `GET /api/v1/auth/me` | Mevcut principal (id, email, roller, izinler) |
| `POST /api/v1/auth/change-password` | Parola değiştir (tüm oturumları iptal eder) |
| `POST /api/v1/auth/2fa/setup` · `enable` · `disable` | TOTP iki-faktör; üçü de mevcut parolayı ister (`enable`/`disable` ayrıca kodu). 2FA açıkken `setup` 409 döner (anahtar gizli kalır), `enable` yeni kurtarma kodları verir. Açma ve kapama bütün oturumları bitirir. Hesabı aynı anda başka bir istek yazdıysa üçü de `409` döner, hiçbir şey değişmez |
| `GET /api/v1/admin/users` · `roles` · `permissions` | Listeleme (permission korumalı) |
| `POST /api/v1/admin/users/{id}/roles` · `DELETE /api/v1/admin/users/{id}/roles/{role}` | Rol ata/kaldır (`identity:users:manage`; `Administrator` ve `identity:*` izni taşıyan roller için ayrıca `identity:roles:manage`, son admin korunur). İzinler hemen yeniden çözülür, kullanıcının oturumları biter; kaldırma başka bir yazmayla çakışırsa `409`, rol kalır |

### Ek sertleştirme
- **Reverse proxy arkasında:** `UseCoreWeb` pipeline'ın başında `UseForwardedHeaders`'ı çalıştırır. Yalnızca
  `ForwardedHeaders:KnownProxies`/`KnownIPNetworks`'te listelenen kaynakların `X-Forwarded-For` ve `X-Forwarded-Proto`
  başlıkları uygulanır; böylece rate limiter gerçek istemciyi ayırır, istek şeması (ve `Secure` cookie'ler) https olur.
  Liste boşsa hiç kimsenin başlığı uygulanmaz (framework varsayılanı, loopback dahil). `X-Forwarded-Host` işlenmez:
  public adres `Jwt:Authority`'den gelir.
- **Security headers** (her yanıtta): `X-Content-Type-Options`, `X-Frame-Options: DENY`,
  `Referrer-Policy`, `Content-Security-Policy: default-src 'none'; base-uri 'none'; frame-ancestors 'none'` (`form-action` yok: Chrome onu
  form gönderiminden sonraki yönlendirmelere de uygular, girişin son durağı istemcinin başka origin'deki
  `redirect_uri`'sidir; R-159), `Server` başlığı kaldırılır; prod'da **HSTS**.
- **Audit logging:** giriş (başarılı/başarısız), lockout, 2FA, refresh, çıkış, parola değişimi ve sıfırlama, oturum
  iptali, rol atama, davet; `SECURITY` önekli, hesap id'siyle (rol atama ve davette yapanınkiyle de); e-posta (maskeli bile) ve parola/kod/token loglanmaz. Refresh token tekrar kullanımını OpenIddict
  kendisi loglar.
- **Seed** (`Identity:Seed:SeedOnStartup`): `Administrator` rolü tüm beyan edilmiş izinleri, `User` rolü
  `Identity:Seed:UserPermissions` listesini alır (Api: `catalog:products:read`, `payments:read`, `payments:create`);
  opsiyonel admin (parola user-secrets ile; hesap ve rolü tek transaction'da, `AdminEmail`'i zaten kullanan bir hesap
  rolü almaz) ve `Identity:Clients`'taki client'lar. Değişmemiş bir client yeniden
  yazılmaz, secret'ı hâlâ saklı hash'e uyan client hash'ini korur; birlikte açılan örnekler aynı satırda yarışmaz.
- **Admin için 2FA zorunlu:** `Administrator` rolü yalnızca 2FA'sı açık hesapta sayılır (çözümleyicide; rolün kendi
  izinleri dahil). Seed admin parolayla girer, 2FA'yı API'den açar; açma ve kapama izin önbelleğini hemen düşürür.

> **Üretimde mutlaka:** `Jwt:Authority`'yi host'un public https adresine (ya da harici sağlayıcıya) ayarla, imza ve
> şifreleme sertifikalarını host'ta ekle, TLS/HTTPS'i edge'de zorla, gerçek bir `IEmailSender` (SMTP/SendGrid) tak,
> admin parolasını ve client secret'larını user-secrets/ortam değişkeniyle ver, bir **Data Protection anahtar deposu**
> seç (kalıcı volume'da `PersistKeysToFileSystem`, `PersistKeysToDbContext` ya da blob/Redis). Giriş cookie'leri,
> antiforgery token'ları ve onay linkleri bu anahtarlarla korunur; framework'ün varsayılan deposu container
> yenilenince kaybolur ve her örnekte farklıdır. `LoggingEmailSender` yalnızca Development'ta kayıtlıdır; diğer
> ortamlarda `IEmailSender`, imza anahtarları ya da anahtar deposu eksikse uygulama açılışta durur.

**Kaynaklar:** [OWASP Authentication CS](https://cheatsheetseries.owasp.org/cheatsheets/Authentication_Cheat_Sheet.html) ·
[OWASP Password Storage CS](https://cheatsheetseries.owasp.org/cheatsheets/Password_Storage_Cheat_Sheet.html) ·
[OWASP OAuth2 CS](https://cheatsheetseries.owasp.org/cheatsheets/OAuth2_Cheat_Sheet.html) ·
[RFC 9700 — OAuth 2.0 Security BCP](https://www.rfc-editor.org/rfc/rfc9700) ·
[OpenIddict documentation](https://documentation.openiddict.com/) ·
[MS Learn — Policy-based authorization](https://learn.microsoft.com/en-us/aspnet/core/security/authorization/policies?view=aspnetcore-10.0) ·
[MS Learn — Identity model customization](https://learn.microsoft.com/en-us/aspnet/core/security/authentication/customize-identity-model?view=aspnetcore-10.0)

---

## Konfigürasyon

`appsettings.json` (özet):

```jsonc
{
  "ConnectionStrings": { "Database": "Server=localhost;Database=NovaCore;Trusted_Connection=True;TrustServerCertificate=True;Encrypt=True;" },
  "Database":      { "ApplyMigrations": false },   // true: açılışta migration uygula
  "Jwt":           { "Authority": "", "Audience": "novacore.api" },   // Development: https://localhost:5443 (bu host)
  "Identity":      { "Seed": { "SeedOnStartup": false, "AdminEmail": "admin@novacore.local", "AdminPassword": "" },
                     "SignIn": { "LoginPath": "", "InvitationPath": "/accept-invitation", "AllowRegistration": true },   // false: kayıt ucu yok
                     "EmailLimit": { "PermitLimit": 5, "WindowSeconds": 3600 },   // e-posta gönderen anonim uçlar, adres başına
                     "Clients": [] },                // { ClientId, DisplayName, ClientSecret, RedirectUris, PostLogoutRedirectUris, Permissions }
  "Cache":         { "DefaultExpiration": "00:05:00", "PermissionExpiration": "00:05:00" },
  "RateLimiting":  { "PermitLimit": 100, "WindowSeconds": 60 },   // giriş ve hesap uçları 1/10'unu kullanır ("strict")
  "Cors":          { "AllowedOrigins": [] },        // boş = Development'ta her origin (credentials olmadan), diğer ortamlarda hiçbiri
  "ForwardedHeaders": { "KnownProxies": [], "KnownIPNetworks": [] },  // reverse proxy'nin IP'leri / CIDR ağları; boş = başlıklar işlenmez
  "Seq":           { "ServerUrl": "" }              // dolu = Seq'e log gönder
}
```
Çevre değişkeni `OTEL_EXPORTER_OTLP_ENDPOINT` doluysa log, trace ve metrikler OTLP ile dışa aktarılır (ör. Aspire Dashboard, bir OTel collector).
Bu host'ta log'lar OTLP'ye değil Serilog'dan gider (`AddCoreLogging`); seviyeleri kodda sabittir (Information; ASP.NET Core
ve EF Core için Warning), `Logging:LogLevel` onları değiştirmez.
Servisin adı ve sürümü koddan gelir; `OTEL_SERVICE_NAME` ve `OTEL_RESOURCE_ATTRIBUTES` (ör. `service.version=...`) verilirse onlar geçerlidir.

> `Jwt:Authority` her ortamda zorunludur; Development dışında mutlak bir `https` URI olmalıdır.
> Gizli değerler (admin parolası, client secret'ları) için `dotnet user-secrets` ya da ortam değişkenleri kullanın.

Bu bölümler options pattern ile bağlanır ve **uygulama açılırken doğrulanır** (`ValidateOnStart`). Geçersiz bir değer
host'u, ayarın adını veren bir hatayla durdurur:

- `Jwt`: `Authority` her ortamda zorunlu mutlak bir URI (Development dışında `https`), `Audience` boş olamaz.
- `Identity:Clients`: `ClientId` tekil ve Guid değil; redirect URI'leri mutlak; redirect URI'si olmayan (servis)
  client'ın secret'ı olmalı; `Permissions` yalnızca servis client'larında.
- `RateLimiting` ve `Identity:EmailLimit`: `PermitLimit` ve `WindowSeconds` ≥ 1. `Cache:DefaultExpiration` ve `Cache:PermissionExpiration`
  pozitif birer süre.
- `Cors:AllowedOrigins`: her giriş çıplak bir origin olmalı (`https://app.example.com`): yol, sondaki `/` ve `*` yok.
- `ForwardedHeaders:KnownProxies`: IP adresleri (IPv4 dört bölümüyle, `10.0.0` gibi kısaltma yok);
  `ForwardedHeaders:KnownIPNetworks`: CIDR ağları (`10.0.0.0/8`, host bitleri sıfır).
- `Database:ApplyMigrations`: `true`/`false`.

Değerler kayıt anında değil, ilk kullanımda okunur. Bu yüzden `CreateBuilder`'dan sonra eklenen config (ör. testlerde
`ConfigureAppConfiguration`) da geçerlidir.

---

## Veritabanı & Migration

NovaCore hiçbir projeyi bir veritabanına bağlamaz (DECISIONS D-068). Paketler sağlayıcıya referans vermez; sağlayıcıyı
proje seçer, tek bir yerde: host'un `AddModuleDatabase`'i bütün modül context'lerine sağlayıcıyı, bağlantıyı,
`MigrationsAssembly`'yi ve retry'ı verir. Modül yalnızca kendi ayarını verir: `AddModuleDbContext<T>(schema, configure)`
migration geçmişini (`__EFMigrationsHistory`) modülün şemasında tutar, outbox interceptor'ını ekler. Hiçbir modülün
sağlayıcıya bağlanmadığını `ModuleProviderTests` doğrular.

Her modül **kendi DbContext'ine + kendi şemasına** sahiptir (`catalog` / `payments`, `HasDefaultSchema`). Kimlik
sağlayıcının `IdentityServerDbContext`'i (`identity` şeması) eklenti paketinden gelir. Sınırlar veritabanı düzeyinde
uygulanır. Her modül şemasında outbox tabloları da vardır: `outbox_messages` ve `outbox_consumers`.

**Migration'lar host'ta:** migration'lar sağlayıcıya özgüdür (EF Core her sağlayıcı için ayrı bir set ister), bu yüzden
seçilen sağlayıcının setini host tutar: `src/Api/NovaCore.Api/{Catalog,Payments,Identity,MultiTenancy}/Migrations`, her biri için de
bir design-time factory (ortak `DesignTimeDatabase`). Design-time ile çalışma zamanının aynı sağlayıcıyı, migration'ları
ve geçmiş tablosunu kullandığını SQL Server katmanındaki bir test doğrular.

```bash
# Yeni migration (Api = hem -p hem -s; design-time factory sayesinde DB gerekmez)
dotnet ef migrations add <Ad> --project src/Api/NovaCore.Api --startup-project src/Api/NovaCore.Api --context CatalogDbContext --output-dir Catalog/Migrations

# Bu repoda aynı model değişikliği PostgreSQL test katmanının setine de bir migration ister (test projesi = -p ve -s)
dotnet ef migrations add <Ad> --project tests/NovaCore.Api.Tests --startup-project tests/NovaCore.Api.Tests --context CatalogDbContext --output-dir PostgreSql/Catalog/Migrations

# Uygula
dotnet ef database update --project src/Api/NovaCore.Api --startup-project src/Api/NovaCore.Api --context CatalogDbContext
```
Alternatif: `Database:ApplyMigrations=true` ile uygulama açılışta tüm modül migration'larını otomatik uygular
(`DatabaseMigrationService`).

### Sağlayıcılar

| Sağlayıcı | Durum | Not |
|---|---|---|
| SQL Server (`Microsoft.EntityFrameworkCore.SqlServer`) | Şablonun varsayılanı, repo'nun Api host'u; testlerde gerçek sunucuda | SqlClient'ın açıklı Pkcs'i için doğrudan referans (yalnız sağlayıcıyı referans alan proje) |
| PostgreSQL (`Npgsql.EntityFrameworkCore.PostgreSQL`) | Şablonda `--db PostgreSql`; paketler testlerde gerçek sunucuda aynı senaryolarla | `PostgreSQL` lisansı: projenin lisans kapısında adıyla istisna (Y-47) |
| SQLite | Testlerin hızlı katmanı | Şemaları yok sayar (tablolar ve geçmiş tablosu şemasız); `DateTimeOffset`'i karşılaştıramaz, testler tick olarak saklar |
| MySQL / MariaDB, Oracle, diğerleri | Test edilmedi | MySQL/MariaDB'de şema ayrı bir veritabanıdır: "modül başına şema" orada modül başına veritabanı olur (ölçülmedi). Sağlayıcının lisansı proje kapısından adlı istisnayla geçer (MySQL'in resmî sağlayıcısı GPL'lidir, Pomelo MIT) |

- **Sağlayıcı farkları modülün değil veritabanının:** `EF.Functions.Like` kolonun collation'ını izler. SQL Server'ın
  varsayılanı büyük/küçük harfe duyarsızdır, PostgreSQL'inki duyarlıdır; Catalog araması bu yüzden PostgreSQL'de
  büyük/küçük harfi ayırır (`SqlServerQueryTests`, `PostgreSqlQueryTests`). Bir modül sağlayıcıya özgü bir fonksiyon
  (`ILike`) çağırmaz; gerekiyorsa collation'ı veritabanında ya da modelde (`UseCollation`) ayarlayın.
- **Bir projede sağlayıcıyı değiştirmek:** host'ta `AddModuleDatabase` ve `DesignTimeDatabase`'deki çağrı, sağlayıcı
  paketi, bağlantı dizesi ve her context'in migration'ları (yeni sağlayıcıyla yeniden üretilir). Modüller değişmez.

---

## Test

```bash
dotnet test
dotnet test --project tests/NovaCore.Api.Tests -- --filter-class "*.CatalogEndpointsTests"    # tek sınıf (--filter-method: tek test)
```
Testler xUnit v3 (4.x) ile **Microsoft.Testing.Platform** üzerinde koşar: `global.json`'daki `test.runner`, `dotnet test`'i
MTP moduna alır. Çözüm `--solution` ile verilir, xUnit'in kendi seçenekleri `--`'dan sonra gelir.
- **Veritabanı katmanları (`SqlServer/`, `PostgreSql/`):** SQLite'ın gizlediklerini (migration'lar ve içlerindeki SQL,
  şemalar, collation, `decimal`, `DateTimeOffset` sıralaması) gerçek bir SQL Server'da ve PostgreSQL'de sınar.
  Testcontainers, `docker-compose.yml`'deki imajlarla koşu başına birer container açar; Api host'u migration'ları
  açılışta üretimdeki gibi uygular (PostgreSQL'de test projesindeki setle). Aynı senaryolar (migration servisi, outbox,
  ödeme listesi, kimlik sağlayıcıyla giriş) iki sağlayıcıda koşar (`Databases/`). Docker yoksa bu testler atlanır; CI
  `--fail-skips on` ile koşar, orada atlanan test koşuyu kırar.
- **Domain (`NovaCore.Domain.Tests`):** `Result<T>`, `PaginationRequest`/`PagedList<T>`, `Payment`, `Product`, domain
  event'leri; host'suz, saniyeler içinde. CsCheck property testleri ve haftalık mutation testi bu projede.
- **Integration:** gerçek host'u `WebApplicationFactory` ile ayağa kaldırır; her DbContext testte **in-memory
  SQLite**'a takılır. Token'ları bellek içi bir OpenID Connect issuer'ı (`TestIdentityProvider`) üretir.
- **Outbox:** event'in entity ile aynı transaction'da yazıldığı (iki yönlü rollback) ve bir mesajın her handler'a bir
  kez teslim edildiği test edilir. Dispatcher testleri sahte saatle (`FakeTimeProvider`) çalışır: yeniden deneme,
  10 denemede bırakma ve retrying execution strategy altında çalışma da bu testlerde.
- **Stok rezervasyonu:** Catalog ve Payments handler'ları doğrudan çağrılarak test edilir: rezervasyon, üç ret
  nedeni, tekrar teslimde değişiklik olmaması, ödemenin bir kez sonuçlanması. Bir test de akışın tamamını Api host'unda
  gerçek dispatcher'la sahte saati ilerleterek dener (POST'tan Completed'a).
- **Eşzamanlılık:** son birim için aynı anda gelen iki ödemeden biri Completed, biri Failed olur ve stok 0'da kalır.
  Bir test interceptor'ı başka bir yazarı taklit eder: okunduktan sonra değişen stok ürün uçlarında 409, silinen ürün
  404 döndürür.
  Rezervasyonun teslimi ise düşer ve güncel stokla yeniden denenir.
- **Kimlik sağlayıcı:** eklenti, yalnızca çekirdek + eklentiden kurulan bir host'ta (`IdentityServer/`) uçtan uca test
  edilir: Authorization Code + PKCE, refresh **rotation** ve **reuse** (zincir ve authorization iptali), client credentials, sertleştirmeler,
  2FA, oturum uçları, admin API'si. `IdentityServerWiringTests` aynı akışı Api host'unun kendisinde dener.
- **Architecture:** modül sınırlarını zorlar (modüller birbirine yalnızca `*.Contracts` üzerinden bağlı), çekirdek paketlerin
  yalnızca Microsoft paketlerine bağlı olduğunu ve paketler arası bağımlılık yönünü doğrular (`NovaCore.Abstractions`
  ASP.NET/EF içermez), building block'larda assembly taraması olmadığını kontrol eder. Modül sırası ve endpoint listesi
  de testle sabitlenmiştir. `WorkflowPinTests` her GitHub Action'ın bütün workflow'larda (şablonunki dahil) tek ve tam
  bir commit SHA'sına sabitlendiğini doğrular.
- **Şablon (tüketici smoke testi):** `bash eng/template-smoke.sh` ve CI'daki `template-smoke` job'ı bütün paketleri yerel
  bir feed'e pack eder, şablonu kendi hive'ına kurar, `--auth`, `--db` ve `--multitenancy`'nin her bileşimiyle (sekiz)
  birer proje üretir; projeler
  paketleri o feed'den alarak (repo'nun projelerinden değil) uyarılar hata sayılarak derlenir, testleri ve
  `has-pending-model-changes` çalışır, içlerinde repo'ya özgü dosya olmadığı kontrol edilir.

---

## Çekirdeği Dağıtma

İki tamamlayıcı yol:

1. **`dotnet new` template (birincil):** `BMD.NovaCore.Templates` şablon paketi (`src/Templates/NovaCore.Templates`)
   iskeleti paketlere bağlı olarak üretir: Api host, örnek `Todos` modülü, test projesi, CI. Repo'nun kendi dosyaları
   (BuildingBlocks kaynağı, plan belgeleri, `.claude/`, `release.yml`, PublicAPI dosyaları) şablona girmez. Kurulum ve
   kullanım: [Yeni Proje (Tüketici Rehberi)](#yeni-proje-tüketici-rehberi).
   ```bash
   dotnet new install BMD.NovaCore.Templates::0.4.0
   dotnet new novacore -n YeniProje --auth BuiltIn   # ya da External: yalnızca Jwt:Authority, kimlik sağlayıcı yok
   ```
2. **Lokal/özel NuGet paketi (BuildingBlocks için):** yalnızca stabil çekirdeği versiyonlu paketleyip
   bir bug fix'i tüm projelere yayın.
   ```bash
   dotnet pack NovaCore.slnx -c Release -o ./artifacts                               # 0.4.0
   dotnet pack NovaCore.slnx -c Release -o ./artifacts --version-suffix preview.1    # 0.4.0-preview.1
   # artifacts/ klasörünü lokal feed olarak ekleyin, sonra: dotnet add package BMD.NovaCore.AspNetCore (ve ihtiyaca göre diğerleri)
   ```
   - Sekiz kütüphane paketi ve şablon paketi üretilir: çekirdek `BMD.NovaCore.Abstractions`, `BMD.NovaCore.AspNetCore`,
     `BMD.NovaCore.EntityFrameworkCore`; eklentiler `BMD.NovaCore.Serilog`, `BMD.NovaCore.OpenTelemetry`,
     `BMD.NovaCore.Scalar`, `BMD.NovaCore.Identity.OpenIddict`, `BMD.NovaCore.MultiTenancy`; şablon
     `BMD.NovaCore.Templates`. Modüller paketlenmez.
   - **Paket ID'leri `BMD.` önekini taşır, içlerindeki assembly ve namespace'ler `NovaCore.*`'dır** (`BMD.NovaCore.AspNetCore`
     → `using NovaCore.AspNetCore;`). nuget.org'da başka sahiplerin `NovaCore.*` paketleri var (`NovaCore.AspNetCore`,
     `NovaCore.Templates` dahil); paket ID'si her yerde benzersiz olmalı (DECISIONS D-041). Üretilen projenin
     `nuget.config`'i her paketi yalnızca nuget.org'dan alır (package source mapping).
   - Sürüm `Directory.Build.props`'taki `VersionPrefix`'ten gelir. API kararlı olana kadar 0.x kalır.
   - Her paket XML dokümanını, `src/PACKAGE.md`'den gelen README'yi, MIT lisans ifadesini ve repo linkini taşır. Yanında bir `.snupkg` sembol paketi üretilir.
   - Public API `PublicAPI.*.txt` dosyalarında izlenir. İzlenmeyen bir değişiklik build'i kırar. Her sürüm
     `PublicAPI.Unshipped.txt`'leri `PublicAPI.Shipped.txt`'e taşır. Davranış değiştiren sürüm `docs/upgrades/<sürüm>.md` rehberiyle
     çıkar.
   - **Package validation baseline'ı:** `ci.yml`'in `package-validation` job'u ve `release.yml` paketleri
     `-p:PackageValidationBaselineVersion=<son sürüm>` ile pack eder; SDK her kütüphane paketinin o sürümünü indirir ve
     ikili kırıcı değişiklikte pack'i durdurur. Sürüm iki yerde, `PACKAGE_BASELINE_VERSION` env'inde durur: **her
     yayından sonra ikisi birlikte yayımlanan sürüme yükseltilir.** `Directory.Build.props`'a yazılmaz: baseline her
     restore'da `PackageDownload` olur ve pack etmeyen her restore da önceki sürümün paketlerini indirirdi (RESEARCH
     R-162). Baseline paketleri nuget.org'dan iner; yerelde baseline'la pack de token istemez.
   - Yayın `.github/workflows/release.yml` ile yapılır. `VersionPrefix` ile eşleşen bir `v*` tag'i (ör. `v0.4.0`; önizleme için `v0.4.0-preview.1`) nuget.org'a push eder (DECISIONS D-108).
     `build` job'u yalnızca okuma izniyle derler, test eder, pack eder ve kütüphane başına bir CycloneDX SBOM'u üretir.
     `publish` job'u `release` environment'ında sahibinin onayını bekler; paketlerin build provenance'ını imzalar
     (`actions/attest`) ve `.snupkg`'leriyle push eder (DECISIONS D-051 (6)). nuget.org anahtarı saklanmaz: Trusted
     Publishing job'un OIDC token'ını bir saatlik anahtarla değiştirir (`NuGet/login`, repo değişkeni `NUGET_USER`).
   - 0.2.0 ve öncesi yalnız GitHub Packages'a çıktı. `.github/workflows/republish.yml` (elle tetiklenir, `republish`
     environment'ında onay bekler) bir sürümün `release.yml` koşusunun paketlerini yeniden derlemeden indirir, her
     birinin o koşunun imzaladığı provenance'ı taşıdığını `gh attestation verify` ile doğrular ve şablon paketi
     dışındakileri nuget.org'a push eder. Kaynak koşunun artifact'idir (90 gün; 0.2.0'ınki 2027-02-26'ya kadar).

---

## Paket / Lisans Tablosu

| Paket | İşlev | Lisans |
|---|---|---|
| Mapperly (Riok) | Object mapping (source-gen) | **Apache-2.0** |
| Scalar.AspNetCore | OpenAPI arayüzü (`NovaCore.Scalar` eklentisi) | **MIT** |
| Serilog.AspNetCore | Structured logging (`NovaCore.Serilog` eklentisi) | **Apache-2.0** |
| OpenTelemetry.* | Observability (`NovaCore.OpenTelemetry` eklentisi) | **Apache-2.0** |
| Microsoft.AspNetCore.OpenApi / Caching.Hybrid / JwtBearer / Http.Resilience | Microsoft-yerleşik (`NovaCore.AspNetCore`) | **MIT** |
| Microsoft.EntityFrameworkCore.Relational / Extensions.Hosting.Abstractions / Options.ConfigurationExtensions / Diagnostics.HealthChecks.EntityFrameworkCore | Microsoft-yerleşik (`NovaCore.EntityFrameworkCore`) | **MIT** |
| Microsoft.AspNetCore.Identity.EntityFrameworkCore | Kullanıcı/rol deposu (`NovaCore.Identity.OpenIddict`) | **MIT** |
| OpenIddict.Server.AspNetCore / OpenIddict.EntityFrameworkCore | OpenID Connect sağlayıcı (`NovaCore.Identity.OpenIddict` eklentisi) | **Apache-2.0** |
| Microsoft.EntityFrameworkCore.SqlServer | EF Core sağlayıcı (Api host'u; paketler sağlayıcıya bağlanmaz, D-068) | **MIT** |
| Npgsql.EntityFrameworkCore.PostgreSQL / Npgsql | PostgreSQL test katmanının sağlayıcısı ve sürücüsü (yalnız testler) | **PostgreSQL** (adlı istisna, D-068, D-072) |
| Testcontainers.MsSql / Testcontainers.PostgreSql, Respawn | Gerçek veritabanı test katmanları (yalnız testler) | **MIT** / **Apache-2.0** |
| Microsoft.CodeAnalysis.PublicApiAnalyzers | Public API takibi (yalnızca build, pakete girmez) | **MIT** |
| Microsoft.CodeAnalysis.BannedApiAnalyzers | Yasak API'ler, `src/` altında (yalnızca build, pakete girmez) | **MIT** |
| Meziantou.Analyzer | Ek analizör kuralları, her projede (yalnızca build, pakete girmez) | **MIT** |
| Polly.Core / Extensions / RateLimiting | Geçişli: `Microsoft.Extensions.Http.Resilience`'ın bağımlılığı | **BSD-3-Clause** (adlı istisna, D-052) |
| nuget-license, CycloneDX (dotnet tool) | Lisans kapısı, SBOM (yalnızca CI ve yayın, pakete girmez) | **Apache-2.0** |
| Roslynator CLI (dotnet tool) | Haftalık kullanılmayan kod raporu (pakete girmez) | **Apache-2.0** |
| Schemathesis, ZAP (Docker imajları) | Haftalık DAST taraması, `dast.yml` (pakete girmez, hiçbir projeye referans değildir) | **MIT** / **Apache-2.0** |
| dotnet-sonarscanner | Yalnızca CI'daki `sonar` job'unda kurulur, hiçbir projeye referans değildir; indirdiği Sonar analizörleri SSALv1 (D-045, K4: kullanıcı onayı) | **LGPL-3.0** |

CI'daki lisans kapısı (`eng/check-licenses.sh`) geçişliler dahil her paketi denetler: MIT ya da Apache-2.0 olmalı;
Microsoft paketleri (`Microsoft.*`, `System.*`) lisansa bakılmadan geçer (Y-47), getirdikleri paketler yine denetlenir.
Adlı istisnalar DECISIONS'taki kayıtlarla vardır: `Polly.*` yalnız geçişli olarak (D-052) ve projenin seçtiği veritabanı
sağlayıcısıyla sürücüsü, tam paket adlarıyla (D-068): bu repo'da PostgreSQL test katmanınınkiler. Bir ad yalnız kendisini
geçirir; aynı aileden başka bir paket (`Npgsql.NodaTime`) kapıda kalır. Şablonun ürettiği proje aynı kapıyı kendi
`eng/check-licenses.sh`'ıyla taşır.

> ⚠️ **MediatR (v13+) ve AutoMapper (v15+) artık ticari** (Lucky Penny). NovaCore bunları kullanmaz. Başka bir mediator
> ya da request-dispatch soyutlaması da eklenmez (DECISIONS Y-01): handler'lar bağımlılıklarını minimal API DI'dan alır.

---

## Kararı Değiştirecek Eşikler

- **Tam Clean Architecture'a geç** → yalnızca bir modül gerçekten karmaşık DDD/invariant içeriyorsa, sadece o modül için.
- **Redis L2 cache ekle** → bir `IDistributedCache` (Redis) kaydet; HybridCache otomatik benimser.
- **Harici bir IdP'ye geç (Keycloak, Entra)** → `Jwt:Authority`'yi ona çevir ve o IdP'nin kullanıcıları için bir
  `IPermissionResolver` kaydet; çekirdek değişmez.
- **Runtime .dll eklenti mimarisi** → üçüncü partiler senin derlemen olmadan modül yüklemeliyse (tek-geliştirici için neredeyse hiç gerekmez).

---

### Notlar
- .NET 10 LTS'tir (Kasım 2025 → ~Kasım 2028).
- HybridCache .NET 9'dan beri GA/production-ready. `Microsoft.Extensions.Caching.Hybrid` 10.0.0 artık deneysel
  uyarısı (EXTEXP0018) üretmiyor, bu yüzden bastırma da yok.
- Modüller açıkça kaydedilir (`AddModule<TModule>()`); assembly taranmaz.
