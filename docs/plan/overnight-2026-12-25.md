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
| O-00 | Derin inceleme (paralel okuyanlar), bulguları audit dosyasına işle, bu tabloyu yeniden sırala | hepsi | ⏳ |
| O-01 | `CreatePayment` sığmayan tutarı 400 ile reddeder | G-02 | ✅ `3f190e9` |
| O-02 | `/connect/*` istek iptalini geçirir | G-05 | ➖ gereksiz: kod zaten geçiriyor |
| O-03 | Outbox: geri alınan transaction'da event kaybı | G-03 | ➖ hata değil: EF izleyicisiyle aynı davranış, belgeli |
| O-04 | Outbox: düşen context için geri çekilme | G-04 | ⏳ |
| O-05 | Dependabot güncellemeleri (postgres 19 hariç: ana sürüm) | G-09 | ⏳ |
| O-06 | Arama jokerleri kaçırılır, sayfalama tek sıra tutar (O-07 ile tek commit: aynı sorgu) | G-06, G-07 | ✅ `84df6bf` |
| O-08 | OpenAPI şema dönüştürücüleri | G-08 | ⏳ |
| O-09 | `SECURITY.md` | G-10 | ⏳ |
| O-10 | Şablon: Dependabot NuGet, `CompleteTodo` eşzamanlılığı | G-11, G-13 | ⏳ |
| O-11 | Coverage toleransı tamsayıyla | G-12 | ⏳ |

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

## Günlük (UTC)

- 21:57 Başladı. 5 saatlik limit %92 dolu (23:50'de sıfırlanır), haftalık %22. O zamana kadar yalnız ucuz işler.
- 22:05 Birinci geçiş ve bu plan yazıldı.
- 22:07 Yerel temel test koşusu 7 dk'da bitmedi, durduruldu; temel olarak aynı commit'in yeşil CI koşusu alındı.
- 22:21 O-01 ve O-06 bitti. Build 0 uyarı, tam test 929/929 (SQL Server ve PostgreSQL dahil, atlanan yok). Önce kırmızı: tutar, `%`, `_`, ürün sırası. Ödeme sırası ve `[` testlerinin kırmızısı görülmedi (SQLite'ta geçiyorlardı, gerçek veritabanında düzeltmeden önce koşulmadı).
- 22:22 5 saatlik limit %98: 23:50 UTC'ye kadar duraklatıldı. Sıradaki: O-00.
- 22:23 Kullanıcının 22:02 tarihli mesajı okundu: iş yerelde kalır. Branch o ana kadar GitHub'a push edilmişti (son push `44d9e37`); uzak branch silinmedi, karar kullanıcının.

## Devam ederken

- Tam test: `dotnet build NovaCore.slnx -v q`, sonra `bash artifacts/overnight/test.sh` (commit'lenmeyen yerel betik; paralel parçalar, ad verilirse yalnız o parçalar). Test koşarken build alınmaz: DLL'ler kilitli.
- Kod ve test maddelerini alt ajan yazar; aynı anda tek yazan, okuyanlar paralel.
