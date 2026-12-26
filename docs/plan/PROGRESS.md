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
| 0.2.1 bakımı | ✅ merge edildi; ayrıca yayımlanmadı, içeriği 0.3.0 ile çıktı (D-110 (1)) | `bakim/0.2.1` (`main`'den) | 2026-12-24 | 2026-12-24 | 2026-12-24 (kullanıcı isteği, PR #81 merge commit'i `547df5f`; CI yeşil, 838/838) |
| 11 | ✅ merge ve yayın tamam: `v0.3.0` nuget.org'da | `faz/11-tuketici-parcalari` (`bakim/0.2.1`'den) | 2026-12-24 | 2026-12-24 | 2026-12-25 (kullanıcı isteği, PR #82 merge commit'i `760862f`; CI yeşil, 885/885) |
| 0.3.1 (gece denetimi, `overnight-2026-12-25.md`) | ✅ merge edildi; yayın kullanıcıda | `feat/overnight-gaps` (`main`'den) | 2026-12-25 | 2026-12-25 | 2026-12-25 (kullanıcı isteği, PR #84 merge commit'i `27f1eeb`; CI yeşil, 1297/1297). Yama numarası kullanıcının kararı: yeni public API de var, D-089 (1) buna minor der |
| 0.3.1'in kalan işleri | ✅ merge edildi; yayımlanmamış 0.3.1'in içinde | `bakim/kalan-isler` (`main`'den) | 2026-12-25 | 2026-12-25 | 2026-12-25 (kullanıcı isteği, PR #90 merge commit'i `1add973`; CI yeşil) |
| Üç ürün kararı (DA-16…DA-18) | ✅ PR #96; merge ve `v0.4.0` tag'i kullanıcının isteği (2026-12-26) | `bakim/uc-urun-karari` (`main`'den) | 2026-12-25 | 2026-12-26 | Sürüm 0.3.1 yerine **0.4.0** (kullanıcı, 2026-12-26; D-089 (1)); 0.3.1 hiç yayımlanmadı |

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

DA-1…DA-12 2026-11-27'de DECISIONS'a işlendi: D-099 (DA-1…6), D-100 (DA-7, 8), D-101 (DA-9…12). Tablo arşivde. DA-13…DA-15 → D-107; DA-15'in token'lı kısmı D-110 (2) ile kalktı.

| DA | Karar | Gerekçe |
|---|---|---|
| DA-16 | Üretimde sağlık uçları: `app.UseCoreProbes()`, yalnız `HealthChecks:ProbePort`'ta, ayar boşsa kapalı. D-022'nin "o gün port tabanlı bir seçenek eklenir" cümlesini uygular; `MapDefaultEndpoints` Development'a özel kalır. Modül veritabanı kontrolleri 5 sn'de düşer | Kullanıcı, 2026-12-25. Şablonun kendi kopyası pakete taşındı: tüketici kopyalamaz, gerçek Kestrel'de test edilir (R-049) |
| DA-17 | Davet e-postasında isteğe bağlı kurum **adı** (`InviteAsync(email, tenantName, ct)`, `AccountEmail.TenantName`); kurum id'si yok, ad saklanmaz. D-111 (2)'deki "`InviteAsync` aynı kalır"a ekleme | Kullanıcı, 2026-12-25. İki eklenti birbirini tanımaz; adı ürün verir |
| DA-18 | `AddModuleDbContext` audit interceptor'ını kendisi ekler; eski satır duruyorsa bir kez kalır. `ICurrentUser`'ı olmayan host `system` damgalar | Kullanıcı, 2026-12-25. Satırı unutan modül hatasız, boş damgayla kaydediyordu |


### Kullanıcıya kalanlar

Ön onaylı olmayan ya da ortamın engellediği işler (D-096 (5)). Koşu bunlarda durmaz, buraya yazıp sıradaki işe geçer.

| İş | Neden | Ne gerekli |
|---|---|---|
| 0.4.0'ın yayın onayı | `release` ortamı kullanıcının onayını bekler | GitHub'da onay; sonra baseline 0.4.0'a yükselir (`ci.yml`, `release.yml`) |
| nuget.org'da 0.2.0'ı "deprecated" işaretlemek; CRM-Nominal ve MeshClick'in 0.4.0'a geçişi | Yayın hesabı ve tüketici repoları kullanıcının | 0.4.0 yayımlanınca |
| GitHub'da private vulnerability reporting kapalı | Repo ayarı | Settings → Security'den açılır; `SECURITY.md`'nin düğmesi o zaman görünür |
| `package-policy.json`'daki `protectedPaths` yerelde kaldırılmış durumda | Korumalı dosya, kullanıcı değiştirdi | Koşular bitince geri alınır |
| Uzak `feat/overnight-gaps` branch'i | Merge edildi, silmek kullanıcının | GitHub'dan silinebilir |
| `BMD` önek başvurusu (D-048 (1)) | nuget.org hesabı kullanıcının | Yapıldıysa bu satır kalkar; 0.2.0'ın nuget.org'a taşınması bitti (republish koşusu 2026-12-15, yeşil) |

## Adımlar

Biçim: `- [x] F0.3 (abc1234): not`. Not en çok iki satırdır: ne yapıldı, koşulan test sınıfları, doğrulamaya kalan. Gerekçe D/R kaydına, ayrıntı commit mesajına yazılır.

Biten fazların adımları: [PROGRESS-ARSIV.md](PROGRESS-ARSIV.md#adımlar).

## Açık sorular (Q)

Yalnız cevabı beklenen sorular. Cevaplanan soru cevabıyla birlikte arşivin "Cevaplanmış sorular" bölümüne taşınır; kalıcı sonucu DECISIONS'a D-kaydı olarak yazılır. Sıradaki ID: **Q-64**. Q-40 sürüyor: izlenmeyen `.agents/`, `.codex/`, `AGENTS.md` dosyalarına dokunulmaz.

| ID | Soru | Ne zaman gerekli | Cevap |
|---|---|---|---|

## Son devir notu

> Yalnız en son not durur. Yeni not yazılırken bir önceki arşivin "Eski devir notları" bölümünün en üstüne taşınır (D-097).

**2026-12-25, üç ürün kararı (kullanıcı: "üçünü de önerdiğin gibi yap ve PR aç"), branch `bakim/uc-urun-karari`.** Karar başına bir commit; kararlar DA-16…DA-18, ayrıntı CHANGELOG'da.

- **Davranış değişikliği:** audit satırını bilerek eklemeyen bir modül context'inin `IAuditableEntity` satırları artık damgalanır. Eski satırı duran modül değişmeden çalışır.
- **0.3.0 şablonundan üretilmiş proje** kendi `HealthCheckProbeOptions`'ıyla çalışmaya devam eder; isterse `app.UseCoreProbes()`'a geçer.
- **Kullanıcıda:** `v0.4.0`'ın yayın onayı (GitHub `release` ortamı); DA-16…DA-18'in DECISIONS'a işlenmesi (korumalı dosya).
- Q-40 sürüyor.
