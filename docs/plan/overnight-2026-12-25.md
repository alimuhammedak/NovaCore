# Gece planı (2026-12-25)

> Kullanıcının isteği: NovaCore'un boşluklarını bul, planla, 10:00'a (07:00 UTC) kadar kapat. Bulgular: [gaps-2026-12-25.md](../audit/gaps-2026-12-25.md).
> Bu dosya tek devam noktasıdır: oturum kesilirse ilk `⏳` maddeden sürer. Branch: `feat/overnight-gaps`.

## Kurallar

- Madde başına bir commit, davranış değişikliğinde önce kırmızı sonra yeşil test. Her maddeden sonra build 0 uyarı ve tam test yeşil.
- **Her şey yerelde kalır (kullanıcı, 22:02 UTC, ilk isteğin yerine):** push yok, PR yok; commit'ler yalnız yerel `feat/overnight-gaps` branch'ine.
- Yapılmaz: `main`'e merge, NuGet yayını, tag, repo ayarı ya da secret değişikliği, DECISIONS/PLAN/`.claude` düzenlemesi, "Yapılmayacaklar", yeni üçüncü taraf paket, uyarı bastırma.
- Yalnız maddenin dosyaları stage'lenir. `.claude/hooks/package-policy.json` (kullanıcının yerel değişikliği), `.agents/`, `.codex/`, `AGENTS.md` ve `settings.local.json.bak-*` commit'lenmez.
- Tam test bağımsız parçalara bölünür ve birlikte koşar; makinede boş bellek az, bu yüzden Docker katmanları tek parçada kalır.

## Maddeler

| # | Madde | Bulgu | Durum |
|---|---|---|---|
| O-00 | Derin inceleme | hepsi | ✅ |
| O-01 | `CreatePayment` sığmayan tutarı 400 ile reddeder | G-02 | ✅ `3f190e9` |
| O-06 | Arama jokerleri kaçırılır, sayfalama tek sıra tutar | G-06, G-07 | ✅ `84df6bf` |
| O-04 | Outbox: düşen context geri çekilir (10, 20, 40, 60 sn) | G-04 | ✅ `94ec611` |
| O-12 | Kimlik: kaybedilen kayıt başarı diye dönmez (rol silme, her yerden çık, 2FA) | G-14…G-16 | ✅ `4ff361e` |
| O-13 | Kimlik: kilitlenme sayacı paralel denemede eksilmez | G-17 | ✅ `7abd191` |
| O-14 | Outbox: yazılamayan hata metni modülü tıkamaz | G-18 | ✅ `30fe786` |
| O-05 | Bağımlılıklar: Dependabot güncellemeleri tek seferde (postgres 19 hariç), codeql grubu, compose ana sürümleri yok sayılır | G-09, G-27 | ✅ `f8d3021` |
| O-16 | Güvenlik testleri (önce üretim satırı bozulup testin yakaladığı görülür) | G-23 | ✅ `f29f6c2` |
| O-15 | Metinde NUL 400 döner | G-19 | ✅ `23b11c9` |
| O-18 | `PaginationRequest` varsayılanları | G-20 | ✅ `f2773fe` |
| O-19 | Eşzamanlı üye ekleme | G-21 | ✅ `8252133` |
| O-08 | OpenAPI şema dönüştürücüleri | G-08 | ✅ `c55feb2` |
| O-17 | Kalan test boşlukları | G-24 | ✅ `74c6b12` |
| O-20 | Belge düzeltmeleri, ölü `Logging` bölümü | G-22, G-25 | ✅ `d533658` |
| O-21 | Haftalık CI koşusu (repo ve şablon) | G-26 | ✅ `499db38` |
| O-09 | `SECURITY.md` | G-10 | ✅ `4875b50` |
| O-10 | Şablon: Dependabot NuGet, `CompleteTodo` eşzamanlılığı | G-11, G-13 | ✅ `94738f7` |
| O-11 | Coverage toleransı tamsayıyla | G-12 | ✅ `429dadd` |
| O-23 | İki tüketicinin de etrafından dolaştığı iki ekleyici parça: `TenantDirectory.MemberAsync` ve public `IdentityRoles` | G-28 | ✅ `259e919` |
| O-25 | Giden HTTP: POST ve PATCH kendiliğinden yeniden denenmez | G-31 | ✅ `221f690` |
| O-27 | E-posta kuyruğu: takılan tek gönderim bütün hesap postasını durdurmaz (sabit zaman aşımı) | G-33 | ✅ `621369c` |
| O-26 | Kimlik: kaybedilen rol ataması tekrarlanır, ilk yönetici tek transaction'da açılır, şifre değişince oturum iptali istek iptaline takılmaz | G-32 | ✅ `cc7e51b` |
| O-24 | Kurum silme: TPC eşlemeli veri sessizce kalmaz, hata verir | G-30 | ✅ `189ae79` |
| O-28 | `OTEL_SERVICE_NAME` dikkate alınır | G-34 | ✅ `7ceecbe` |
| O-29 | İnceleme bulguları, kimlik ve outbox: tekrarlanan damga çağıranın hesabına işlenir, `/logout-all` her hatada token iptal eder, iptal testleri önbelleği ve rolü de sınar, outbox temizliğinin hatası teslimatı yavaşlatmaz | inceleme | ✅ `3e04c1a` |
| O-30 | İnceleme bulguları, OpenAPI ve araçlar: JSON Patch tek şema kalır, araç listesi `.config/`e taşınır (Dependabot yalnız orayı okur) | inceleme | ✅ `296a475` |
| O-22 | Kapanış: şablon smoke testi, paket doğrulaması, coverage, branch'in kod incelemesi | hepsi | ✅ `8fe10a5` |
| O-31 | Üçüncü tur: mutation testinin sağ kalanları, kullanılmayan kod, çalışan Api ile uçtan uca deneme; bulunan küçük boşlukların düzeltilmesi. 04:50 UTC sonrası, 06:30 UTC sonrası yeni iş yok | yeni | ✅ `6b8c0a0` |
| O-32 | Dördüncü tur: kurum izolasyonu, outbox ve audit'te beş hata (yalnız owned entity değişen satır; kopan varlığın event'i; silinen üyenin önbellekteki erişimi; PostgreSQL'de UTC olmayan `cutoff`) | yeni | ✅ `95e36e0` |
| O-33 | README rehberinin koda karşı denetimi: derlenmeyen iki örnek, yanlış `DELETE` yolu, eksik anonim uç listesi | yeni | ✅ `0c80ae8` |
| O-34 | Kopuk kopya başka kurumun owned satırını ya da ikinci tablodaki (TPT) sütunlarını değiştiremez; sürüm 0.3.1 (kullanıcının isteği, 2026-12-25) | SONRAYA | ✅ `8fe4a1e` |

Düşenler: O-02 (kod iptali zaten geçiriyor), O-03 (hata değil), O-07 (O-06 ile birleşti).

## Verilen kararlar

| Karar | Gerekçe |
|---|---|
| Belgeler Türkçe | `docs/plan/` Türkçe; kod, commit ve PR İngilizce |
| Tek yerel branch, PR yok | Kullanıcının yerelde kalsın mesajı; madde başına commit ayrı incelenebilir |
| Kalıcı kararlar DECISIONS'a yazılmaz, burada aday kalır | Dosya korumalı; kullanıcı işler |
| PROGRESS'e dokunulmaz | Bu koşu faz değil; canlı durum burada |

## Kullanıcıya kalanlar

- `package-policy.json`'daki `protectedPaths` yerelde hâlâ kaldırılmış durumda (PROGRESS devir notu: koşu bitince geri alınır).
- CRM-Nominal: 0.2.0 değil 0.3.0'a geçmeli. nuget.org'da 0.2.0'ı "deprecated" işaretlemek yayın sahibinin işi.
- **Ürün kararı isteyen eksikler** (iki tüketici de kendi çözümünü yazmış, G-29):
  1. Üretimde sağlık uçları (D-022 açık bıraktı): CRM `/health`'i her ortamda herkese açıyor, MeshClick port ile sınırlıyor. Öneri: port ile sınırlı bir probe eklentisi.
  2. Davet e-postasında kurum bilgisi: `InviteAsync`'e isteğe bağlı bağlam. Güvenlik tercihi: kurumun posta kutusu linki görebilir.
  3. Audit interceptor'ının `AddModuleDbContext` ile kendiliğinden gelmesi: davranış değişikliği, mevcut satırlar iki kez kaydeder.

- **Branch yalnız bu makinede güncel.** GitHub'daki `feat/overnight-gaps` kopyası 22:22'de kaldı (`44d9e37`): silmek ya da push edip PR açmak kullanıcının kararı. Haftalık CI koşusu ve Dependabot değişiklikleri ancak `main`'e girince çalışır.
- GitHub'da private vulnerability reporting kapalı: Settings → Security'den açılınca `SECURITY.md`'nin anlattığı düğme görünür.
- `eng/openapi-breaking-accepted.txt`'e üç satır eklendi (ad ve açıklamada NUL artık 400): gözden geçirilmeli.
- Bu makinede `dotnet ef` çalışmıyor: `~/.dotnet/toolResolverCache/1/dotnet-ef` silinmiş bir klasörü gösteriyor. Denenmemiş çözüm: o dosyayı silip `dotnet tool restore`.
- MeshClick'in `AccountLinks.LinkForAsync`'i `UpdateSecurityStampAsync`'in sonucuna bakmıyor: kayıp bir kayıttan sonra gönderdiği link ölü. O-29 bunu paket tarafında kapatır; tüketici yeni sürümü alınca düzelir.
- PostgreSQL 19 (Dependabot #64) alınmadı: ana sürüm yükseltmesi.
- Bilerek açık bırakılan: hesap ile rol kaydı arasında süreç çökerse hesap rolsüz kalır; `TenantDirectory`'de kurum adı ve subject'te NUL PostgreSQL'de hata atar; G-35, G-36.

## Günlük (UTC)

- 21:57 Başladı. 5 saatlik limit %92 dolu (23:50'de sıfırlanır), haftalık %22. O zamana kadar yalnız ucuz işler.
- 22:05 Birinci geçiş ve bu plan yazıldı.
- 22:07 Yerel temel test koşusu 7 dk'da bitmedi, durduruldu; temel olarak aynı commit'in yeşil CI koşusu alındı.
- 22:21 O-01 ve O-06 bitti. Build 0 uyarı, tam test 929/929 (SQL Server ve PostgreSQL dahil, atlanan yok). Önce kırmızı: tutar, `%`, `_`, ürün sırası. Ödeme sırası ve `[` testlerinin kırmızısı görülmedi (SQLite'ta geçiyorlardı, gerçek veritabanında düzeltmeden önce koşulmadı).
- 22:22 5 saatlik limit %98: 23:50 UTC'ye kadar duraklatıldı. Sıradaki: O-00.
- 22:23 Kullanıcının 22:02 tarihli mesajı okundu: iş yerelde kalır. Branch o ana kadar GitHub'a push edilmişti (son push `44d9e37`); uzak branch silinmedi, karar kullanıcının.
- 23:54 Limit sıfırlandı. Dört okuyan ve O-04 yazanı koştu; bulgular audit dosyasına işlendi, tablo yeniden sıralandı.
- 00:24 O-04, O-12, O-13 bitti ve üretim diff'i okundu; tam test 947/947, atlanan yok. Kaybedilen kayıt 409 döner; güvenlik damgası ve kilitlenme sayacı en çok 5 kez taze hesapla tekrarlanır (`LostWriteRepeatingUsers`, internal). Bilinen kalan: yeni açılan hesabın `User` rolü ve seeder'ın Administrator ataması aynı yarışta sessizce düşebilir.
- 00:58 O-14, O-15, O-18, O-19 bitti, üretim diff'i okundu; tam test 988/988. `eng/openapi-breaking-accepted.txt`'e üç satır eklendi (NUL artık 400; betiğin kendi yolu). Kalan: `TenantDirectory`'de kurum adı ve subject'te NUL PostgreSQL'de hâlâ hata atar.
- 01:08 O-05, O-21, O-11 bitti, diff okundu; tam test 988/988, geri yüklemede NU19xx yok. PostgreSQL 19 (#64) bilerek alınmadı. Haftalık koşu GitHub'da ancak `main`'e girince görülür.
- 01:29 O-16, O-17 bitti: her test, koruduğu satır bozulunca kırmızı görüldü; tam test 1017/1017. Testler gerçek bir hata buldu ve kapattı: kurum filtresinin adını kullanan modül filtresi reddedilmek yerine sessizce kayboluyordu.
- 01:29 İkinci denetim turu başladı (salt okunur, iki ajan): tüketicilerin (CRM-Nominal, MeshClick) etrafından dolaştığı eksikler; ilk turda bakılmayan alanlar. O-08 ve O-10 yazılıyor.
- 01:56 O-08, O-10 bitti; tam test 1033/1033, şablonun 8 birleşimi derlendi ve testleri geçti, check-openapi yeşil. Makinedeki `~/.dotnet/toolResolverCache/1/dotnet-ef` silinmiş bir klasörü gösteriyor: repoda `dotnet ef` bu yüzden çalışmıyor (dokunulmadı, kullanıcıya).
- 02:41 O-23…O-28 bitti, üretim diff'i okundu; O-20 ve O-09 yazıldı. Tam test 1062/1062, atlanan yok. Seçimler: PUT ve DELETE yeniden denenmeye devam eder; e-posta sınırı sabit 1 dk; `AdminEmail`'i zaten kullanan hesaba rol verilmez; `Logging:LogLevel` silindi (Serilog seviyeleri kodda sabit). Kalan: hesap ile rol kaydı arasında süreç çökerse hesap rolsüz kalır. GitHub'da private vulnerability reporting kapalı (kullanıcıya).
- 02:48 Kapanış: paket doğrulaması (0.3.0'a karşı) ve Release build yeşil, coverage koşuyor. Branch incelemesi (iki okuyan ajan) bitti: kritik ya da yüksek bulgu yok; altı bulgu koda karşı doğrulandı ve düzeltilecek: tekrarlanan güvenlik damgası çağıranın kopyasında eski kalıyor; outbox temizliği hatası teslimatı yavaşlatıyor; `/logout-all` kayıp olmayan hatada token'ları bırakıyor; iptal testlerinde önbellek ve rol eksik; JSON Patch şemaları bölünüyor; Dependabot kökteki `dotnet-tools.json`'ı görmüyor (`.config/` arıyor).
- 02:52 Kapanış kapıları yeşil: paket doğrulaması, coverage (satır %97,7, dal %86; taban 96,6 ve 83,2), check-openapi, lisanslar, workflow lint. Şablon smoke testi düzeltmelerden sonra koşacak.
- 03:21 O-29 ve O-30 bitti, üretim diff'i okundu; tam test 1072/1072, atlanan yok. Seçimler: `/logout-all` damga kaydedilemese de token'ları iptal eder ve 409 döner; outbox temizlik hatası uyarı olarak (olay 24) her turda loglanır; araç listesi iki yerde de `.config/dotnet-tools.json`. Son kapılar koşuyor (şablon smoke testi dahil).
- 03:36 O-22 bitti, bütün kapılar yeşil: paket doğrulaması (0.3.0'a karşı), Release build, coverage (satır %97,7, dal %86,1; taban yükseltildi), check-openapi 0 hata 6 uyarı, lisanslar, workflow lint, şablonun 8 birleşimi. 5 saatlik limit %85'te: 04:50 UTC'de sıfırlanana kadar yalnız makine işi (mutation testi, kullanılmayan kod taraması); sonra üçüncü denetim turu (O-31).
- 03:44 O-31'in makine işi bitti (`88873d3`), tam test 1073/1073. Mutation skoru: Abstractions %79, Catalog %61, Payments %70 (yalnız Domain.Tests'e karşı); sağ kalanlar mesaj metinleri, eşdeğer değişiklikler ve Api testlerinin kapsadığı `StockReservation`; tek gerçek boşluk (`PageSize` 0) test edildi. Kullanılmayan kod: `PasswordResetCodes.Digits` silindi. Kalan: çalışan Api ile uçtan uca deneme, 04:50 UTC'den sonra.
- 05:45 O-31 bitti (`6b8c0a0`, `9451b51`). Api gerçek SQL Server'a, şablondan üretilen proje gerçek PostgreSQL'e karşı uçtan uca denendi: kayıt, giriş, PKCE, 2FA, roller, davet, parola sıfırlama, ürün, ödeme, çıkış; Scalar sayfasından giriş gerçek tarayıcıda; veritabanı gidip gelince toparlanma; eksik ayarla üretim başlangıcı. İki gerçek boşluk bulundu ve kapatıldı: ödemenin 201 `Location`'ı hiçbir uca gitmiyordu (`GET /api/v1/payments/{id}` eklendi); üretilen host boşta bile günde modül başına yaklaşık 35.000 SQL logu yazıyordu. Tam test 1076/1076, bütün kapılar yeşil (coverage satır %97,8, dal %86,2; taban yükseltildi). Kendi container'larım silindi. Dördüncü ve son okuma turu başladı.
- 06:20 Koşu bitti. O-32 ve O-33 bitti, üretim diff'i okundu; tam test 1205/1205, atlanan yok; bütün kapılar yeşil. Seçimler: kaydı başarısız olan varlığın outbox satırı, varlık context'ten koparılınca atılır (event tamponuna bakılmaz: `SaveChanges(false)` ile tekrarlanan transaction event kaybederdi). Kalan: kendi tablosundaki owned koleksiyon, kopuk graph ile (SONRAYA). Açık madde yok; hiçbir şey push edilmedi.
- 08:38 Kullanıcı uyandıktan sonra: PR #84 açıldı; O-34 bitti (`8fe4a1e`), 33 test önce kırmızı görüldü, tam test 1297/1297, atlanan yok. SONRAYA'daki çözüm adayı (yalnız sahibi `UPDATE`'e katmak) yetmedi: kapsamın kendi satırına konan yabancı kalem de geçiyordu. Sürüm 0.3.1 (kullanıcının kararı); CI yeşil olunca merge, yayın kullanıcıda.

## Devam ederken

- Tam test: `dotnet build NovaCore.slnx -v q`, sonra `bash artifacts/overnight/test.sh` (commit'lenmeyen yerel betik; paralel parçalar, ad verilirse yalnız o parçalar). Test koşarken build alınmaz: DLL'ler kilitli.
- `node artifacts/overnight/log.js "<satır>" O-xx=<hash>` bu tabloyu ve günlüğü günceller. Kod ve test maddelerini alt ajan yazar; aynı anda tek yazan, okuyanlar paralel.
