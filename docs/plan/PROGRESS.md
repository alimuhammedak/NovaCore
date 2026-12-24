# İlerleme

> Yalnız **canlı durum** (D-097): faz tablosu, süren fazın adımları ve doğrulaması, gece koşusu, cevaplanmamış sorular, en son devir notu. Bu dosya 25 KB'ı aşmaz; aşıyorsa oturum başında önce arşive taşınır.
> Kapanan her kayıt kapandığı anda [PROGRESS-ARSIV.md](PROGRESS-ARSIV.md)'e gider: biten fazın adımları, bir önceki devir notu, cevaplanan soru. Arşiv oturum başında okunmaz; bir kaydın geçmişi gerekirse orada `grep` ile aranır.
> Kapsam dışı bırakılan konular [SONRAYA-BIRAKILANLAR.md](SONRAYA-BIRAKILANLAR.md)'dedir. Adım tanımları [PLAN.md](PLAN.md)'dedir.

## Fazlar

| Faz | Durum | Branch | Başlangıç | Bitiş | Merge |
|---|---|---|---|---|---|
| 0 | ✅ tamam | `faz/0-stabilizasyon` | 2026-09-25 | 2026-09-25 | 2026-09-25 (kullanıcı onayı, `--no-ff`) |
| 1 | ✅ tamam | `faz/1-kutuphane-altyapisi` | 2026-09-25 | 2026-09-25 | 2026-09-25 (kullanıcı onayı, `--no-ff`) |
| 2a | ✅ tamam | `faz/2a-paket-yapisi` | 2026-09-25 | 2026-09-25 | 2026-09-25 (kullanıcı onayı, `--no-ff`) |
| 2b | ✅ tamam | `faz/2b-konfigurasyon` | 2026-09-25 | 2026-09-25 | 2026-09-25 (kullanıcı onayı, `--no-ff`) |
| 2c | ✅ tamam | `faz/2c-yerlesik-karsiliklar` | 2026-09-26 | 2026-09-26 | 2026-09-27 (kullanıcı onayı, `--no-ff`; push 2026-09-27) |
| 3a | ✅ tamam | `faz/3a-kimlik-dogrulama` | 2026-09-27 | 2026-09-27 | 2026-09-27 (kullanıcı onayı, `--no-ff`; push 2026-09-27) |
| 3b | ✅ tamam | `faz/3b-idp` | 2026-09-27 | 2026-09-27 | 2026-09-27 (kullanıcı onayı, `--no-ff`; push 2026-09-28, kullanıcı isteği) |
| 4a | ✅ tamam | `faz/4a-outbox` | 2026-09-28 | 2026-09-28 | 2026-09-28 (kullanıcı onayı, `--no-ff`; push 2026-09-28, kullanıcı isteği) |
| 4b | ✅ tamam | `faz/4b-referans-moduller` | 2026-09-28 | 2026-09-28 | 2026-09-28 (kullanıcı onayı, `--no-ff`; push edilmedi) |
| 4c | ✅ tamam | `faz/4c-tuketici-hazirligi` | 2026-10-20 | 2026-10-20 | 2026-10-20 (kullanıcı onayı, `--no-ff`; push edilmedi) |
| 4d | ✅ tamam | `faz/4d-kimlik-uretim` | 2026-10-20 | 2026-10-20 | 2026-10-20 (kullanıcı onayı, `--no-ff`; push 2026-10-20, kullanıcı isteği) |
| 5 | ✅ tamam | `faz/5-sablon-yayin` | 2026-10-20 | 2026-10-20 | 2026-10-20 (kullanıcı onayı, `--no-ff`; push 2026-10-20; push'taki CI yeşil (`build-and-test`, `template-smoke`); `v0.1.0-preview.1` tag'i kullanıcı onayıyla, release.yml yeşil, 8 paket GitHub Packages'ta) |
| 6a | ✅ tamam | `faz/6a-ci-sertlestirme` | 2026-10-21 | 2026-10-21 | 2026-10-21 (kullanıcı onayı, `--no-ff`; push 2026-10-21, kullanıcı isteği) |
| 6b | ✅ tamam | `faz/6b-kimlik-guvenlik-siniri` | 2026-10-21 | 2026-10-22 | 2026-10-22 (kullanıcı onayı, `--no-ff`, `4909fe4`; push 2026-10-22, kullanıcı isteği) |
| 6c | ✅ tamam | `faz/6c-test-altyapisi` | 2026-10-22 | 2026-10-23 | 2026-10-23 (kullanıcı onayı, `--no-ff`, `64b3ab6`; push 2026-10-23, kullanıcı isteği) |
| 6d | ✅ tamam | `faz/6d-analizor-sikilastirma` | 2026-10-23 | 2026-10-23 | 2026-10-23 (kullanıcı onayı, `--no-ff`, `231b05f`; push 2026-10-23, kullanıcı isteği) |
| 7a | ✅ tamam | `faz/7a-veritabani-ozgurlugu` | 2026-10-23 | 2026-10-24 | 2026-10-24 (kullanıcı onayı, PR #11 merge commit'i `cf895d8`) |
| 7b | ✅ tamam | `faz/7b-cok-kiracililik` | 2026-10-24 | 2026-10-25 | 2026-10-27 (kullanıcı onayı, PR #13 merge commit'i `dba8318`) |
| 8 | ✅ tamam | `faz/8-bassiz-giris` | 2026-11-09 | 2026-11-14 | 2026-11-27 (kullanıcı onayı, PR #35 merge commit'i `611903f`; CodeRabbit'in 12 yorumu sonradan bulgu olarak okunur) |
| 9 | ✅ tamam | `faz/9-bakim` (`faz/8-bassiz-giris` + `main`) | 2026-11-13 | 2026-11-14 | 2026-11-27 (kullanıcı onayı, PR #36 merge commit'i `06316de`) |
| 6e | ✅ tamam (F6e.3 D-102 (2); SQL Server/PostgreSQL katmanları Faz 10'dan sonra, tag'den önce) | `faz/6e-dinamik-denetim` (PR #37, `d2be1d1`) + `faz/6e-dast-ilk-kosu` | 2026-11-13 | 2026-11-27 | 2026-11-27 (kullanıcı onayı, PR #49 merge commit'i `83ad2ef`; CI yeşil) |
| 10 | ✅ tamam; `v0.2.0` yayımlandı (2026-11-28, kullanıcı onayı, tag PR #57'nin merge commit'i `1db1187` üzerinde, release.yml yeşil, 9 paket GitHub Packages'ta) | `faz/10-surum-0.2.0` (`main`'den, `21a3c7e`) | 2026-11-28 | 2026-11-28 | 2026-11-28 (D-106 (3) ön onayı, PR #50 merge commit'i `9028e20`; CI yeşil) |
| 0.2.1 bakımı | 🔄 commit'li, tam paket ve merge bekliyor (D-110 (1)) | `bakim/0.2.1` (`main`'den) | 2026-12-24 | | |
| 11 | 🔄 devam ediyor | `faz/11-tuketici-parcalari` (`bakim/0.2.1`'den) | 2026-12-24 | | |

Durum değerleri: `⏳ başlamadı` · `🔄 devam ediyor` · `⏸ duraklatıldı` (devir notuna bak) · `✅ tamam`

## Gece koşusu (D-096)

Durum: **bitti (2026-11-28), Faz 10 merge edildi (PR #50), tag öncesi işler PR #57 ile merge edildi, `v0.2.0` yayımlandı.** Önceki koşu (Faz 8, 9, 6e) 2026-11-14'te bitti. Kullanıcı `/novacore-night` ile başlatır; kurallar `.claude/skills/novacore-night/SKILL.md`'de. Koşu her turda bu bölümü okur ve günceller.

### İş kuyruğu

| # | İş | Durum | Not |
|---|---|---|---|
| 1 | Faz 10: F10.1 branch, F10.2 inceleme yorumları, F10.3 ürün kararları, F10.4 Dependabot, F10.5 sürüm hazırlığı | ✅ | Adımlar PLAN'da; tag ve yayın yapılmaz (D-102 (1)) |
| 2 | Faz 10: faz sonu incelemesi, PR, merge (D-106 (3)) | ✅ | PR #50, `9028e20` |
| 3 | Sabah raporu ve devir notu | ✅ | Tam paketin Docker katmanları ve `v0.2.0` tag'i kullanıcıya (D-106 (4)) |

### Karar adayları (DA)

DA-1…DA-12 2026-11-27'de DECISIONS'a işlendi: D-099 (DA-1…6), D-100 (DA-7, 8), D-101 (DA-9…12). Tablo arşivde.

| DA | Karar | Gerekçe |
|---|---|---|
| DA-13 | S-10: onay ve sıfırlama linklerinin ortak `TokenLifespan`'ı 6 saat kalır; yalnız yorum düzeltildi | NIST SP 800-63B-4 e-postalanan kurtarma sırrına 24 saate kadar izin verir (R-137); kısa yol 15 dakikalık koddur. `306b6f7` |
| DA-14 | S-11: handler'dan atılan exception kişisel veri değil id taşır (mesaj `OutboxMessage.Error`'a ve loga gider); kod değişmez | Bugünkü handler'lar kişisel veri taşımıyor; yalnız tip adını saklamak sütunun teşhis değerini öldürür. `306b6f7` |
| DA-15 | F10.5: package validation baseline (`PackageValidationBaselineVersion`) `Directory.Build.props`'ta değil, yalnız pack eden iş akışlarında `-p:` ile (restore ve pack adımı), `packages: read` ve `GITHUB_TOKEN` yalnız orada; kök `nuget.config` source mapping'le | SDK baseline'ı her restore'da `PackageDownload` olarak ekliyor (`Microsoft.NET.ApiCompat.targets:18-24`): props'ta olsaydı her geliştirici restore'u ve her CI job'u GitHub Packages token'ı isterdi (D-050). |


### Kullanıcıya kalanlar

Ön onaylı olmayan ya da ortamın engellediği işler (D-096 (5)). Koşu bunlarda durmaz, buraya yazıp sıradaki işe geçer.

| İş | Neden | Ne gerekli |
|---|---|---|
| Dependabot #52…#56 | 0.2.0'dan sonra açıldı | Sonraki bakımda |
| `BMD` önek başvurusu (D-048 (1)) | nuget.org hesabı kullanıcının | Yapıldıysa bu satır kalkar; 0.2.0'ın nuget.org'a taşınması bitti (republish koşusu 2026-12-15, yeşil) |
| 0.2.1 ve 0.3.0'ın tag'i ve yayını (D-110 (5)) | Yayın kullanıcının | Merge'den sonra `v0.2.1`, ardından `v0.3.0`; her yayından sonra baseline yükselir (ci.yml, release.yml) |

## Adımlar

Biçim: `- [x] F0.3 (abc1234): not`. Not en çok iki satırdır: ne yapıldı, koşulan test sınıfları, doğrulamaya kalan. Gerekçe D/R kaydına, ayrıntı commit mesajına yazılır.

Biten fazların adımları: [PROGRESS-ARSIV.md](PROGRESS-ARSIV.md#adımlar).

### Faz 11

- [x] F11.1 (0c2bebe): `TenantDirectory.MembersAsync`, `MembershipsOfAsync`, `RenameAsync`; kapalı kurum yeniden adlandırılır, silinen adlandırılmaz.
  Testler yazıldı, koşulmadı (D-110 (5)): `SqliteTenancyTests`, `SqlServerTenancyTests`, `PostgreSqlTenancyTests`.
- [x] F11.2 (13c4a7c): `AccountInvitations.CreateAccountAsync`; yeni hesap `account_created` (48) olarak denetlenir, `InviteAsync` aynı kalır.
  Testler yazıldı, koşulmadı: `AccountCreationTests`; ayrıca `InvitationTests`, `RegistrationTests`.
- [x] F11.3 (14a4dd5): `AccountEmail` ve `IEmailSender`ın varsayılan gövdeli üyesi; eski gönderici aynı postayı alır, `ToString` link ve kod basmaz.
- [x] F11.4 (8e4308d): `POST /api/v1/auth/session/logout`; `/connect/endsession` ile aynı çıkış adımları, token iptali yok. Testleri tam pakette koşar.
- [x] F11.5 (10c51dd): 429 cevapları `Retry-After` taşır; e-posta sınırı adresin kendi penceresinin kalanını söyler, host `OnRejected`ı ezilmez.
- [x] F11.6: 0.3.0 hazırlığı; `VersionPrefix`, CHANGELOG, README, `PublicAPI` Shipped. Baseline yayına kadar 0.2.0 kalır.

## Açık sorular (Q)

Yalnız cevabı beklenen sorular. Cevaplanan soru cevabıyla birlikte arşivin "Cevaplanmış sorular" bölümüne taşınır; kalıcı sonucu DECISIONS'a D-kaydı olarak yazılır. Sıradaki ID: **Q-64**. Q-40 sürüyor: izlenmeyen `.agents/`, `.codex/`, `AGENTS.md` dosyalarına dokunulmaz.

| ID | Soru | Ne zaman gerekli | Cevap |
|---|---|---|---|

## Son devir notu

> Yalnız en son not durur. Yeni not yazılırken bir önceki arşivin "Eski devir notları" bölümünün en üstüne taşınır (D-097).

**2026-11-28, Faz 10 kapandı ve merge edildi (PR #50, `9028e20`, D-106 (3) ön onayı, CI yeşil; gece koşusu).** Adımları ve doğrulaması arşivin "Adımlar" bölümünde. `main` 0.2.0'a hazır: `VersionPrefix` 0.2.0, PublicAPI Shipped, CHANGELOG `[0.2.0] - 2026-11-28`, baseline 0.1.0'a karşı package validation CI'da yeşil.

- **Tam paket (D-106 (4)), 2026-11-28:** `main` (`789c260`) üzerinde Docker açıkken `dotnet test --solution NovaCore.slnx`: 835/835 geçti, 0 atlandı (SQL Server ve PostgreSQL katmanları dahil), 8 dk. CodeRabbit CLI girişi yapıldı; Faz 8'in CLI incelemesi PR #35 merge edildiği için düştü.
- **Tag öncesi işler (kullanıcının isteğiyle, 2026-11-28):** DA-13…DA-15 → D-107; D-094/D-095 hücreleri düzeltildi; `novacore-night` skill'ine CodeRabbit'in PR #35 notları (…609, …617, …626) işlendi; Dependabot #48 kapatıldı; SonarCloud'da S2068 ve S5122 (L96) false positive işaretlendi, kalite kapısı OK. SDK 10.0.404 kuruldu, `global.json` (kök ve şablon) ona geçti (Dependabot #51'in yerine).
- **CodeRabbit CLI (D-102 (11)):** sürüm aralığı 156 dosya, ücretsiz sınır 150: `src/` `v0.1.0`'a karşı incelendi, 12 bulgu. Düzeltilen (önce kırmızı test): 429 nesnesi her istekte yeni (`RecipientEmailLimitTests`), seeder adresleri metinle karşılaştırır (`ClientSeedTests`). Yanlış pozitif: `PublicAPI.Shipped` (D-102 (1)), `PasswordResetCodes` iadesi (bilinçli "sıkı taraf"). Sekizi koşuluyla SONRAYA'da; kayıt yarışının düzeltmesi CI'da kararsız çıktı (kazananın eşzamanlı yazması), geri alındı ve onlardan biri.
- **Sürüm (2026-11-28, kullanıcı onayı):** PR #57 CI yeşilken merge edildi (`1db1187`), `v0.2.0` tag'i atıldı, release.yml yeşil (9 paket). Ardından baseline 0.2.0'a yükseldi (ci.yml, release.yml) ve DECISIONS `protectedPaths`'e geri eklendi (D-102 (12)).
- **Sürprizler:** Dependabot #48 paketlenen projelere doğrudan `PackageReference` ekliyordu (alınmadı). Baseline SDK'da her restore'da `PackageDownload` olarak giriyor (DA-15, R-162); kök `nuget.config` `auditSources` olmadan kimliksiz restore'u kırabilirdi (V10-1). `AllowRegistration=false` iken anonim `POST /register` 404 değil 401 alır (fallback policy).
- **Sıradaki tag'den önce bilinmesi gerekenler:** baseline sürümü iki yerde (ci.yml `package-validation`, release.yml), her sürümde birlikte yükselir. Q-40 sürüyor.
