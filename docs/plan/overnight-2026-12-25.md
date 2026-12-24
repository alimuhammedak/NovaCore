# Gece planı (2026-12-25)

> Kullanıcının isteği: NovaCore'un boşluklarını bul, planla, 10:00'a (07:00 UTC) kadar kapat. Bulgular: [gaps-2026-12-25.md](../audit/gaps-2026-12-25.md).
> Bu dosya tek devam noktasıdır: oturum kesilirse ilk `⏳` maddeden sürer. Branch: `feat/overnight-gaps`.

## Kurallar

- Madde başına bir commit, davranış değişikliğinde önce kırmızı sonra yeşil test. Her maddeden sonra build 0 uyarı ve tam test yeşil.
- Yapılmaz: `main`'e merge, NuGet yayını, tag, repo ayarı ya da secret değişikliği, DECISIONS/PLAN/`.claude` düzenlemesi, "Yapılmayacaklar", yeni üçüncü taraf paket, uyarı bastırma.
- Yalnız maddenin dosyaları stage'lenir. `.claude/hooks/package-policy.json` (kullanıcının yerel değişikliği), `.agents/`, `.codex/`, `AGENTS.md` ve `settings.local.json.bak-*` commit'lenmez.
- Tam test bağımsız parçalara bölünür ve birlikte koşar; makinede boş bellek az, bu yüzden Docker katmanları tek parçada kalır.

## Maddeler

| # | Madde | Bulgu | Durum |
|---|---|---|---|
| O-00 | Derin inceleme (paralel okuyanlar), bulguları audit dosyasına işle, bu tabloyu yeniden sırala | hepsi | ⏳ |
| O-01 | `CreatePayment` sığmayan tutarı 400 ile reddeder | G-02 | ⏳ |
| O-02 | `/connect/*` istek iptalini geçirir | G-05 | ⏳ |
| O-03 | Outbox: geri alınan transaction'da event kaybı | G-03 | ⏳ |
| O-04 | Outbox: düşen context için geri çekilme | G-04 | ⏳ |
| O-05 | Dependabot güncellemeleri (postgres 19 hariç: ana sürüm) | G-09 | ⏳ |
| O-06 | Arama jokerleri kaçırılır | G-06 | ⏳ |
| O-07 | Sayfalamaya belirleyici ikinci anahtar | G-07 | ⏳ |
| O-08 | OpenAPI şema dönüştürücüleri | G-08 | ⏳ |
| O-09 | `SECURITY.md` | G-10 | ⏳ |
| O-10 | Şablon: Dependabot NuGet, `CompleteTodo` eşzamanlılığı | G-11, G-13 | ⏳ |
| O-11 | Coverage toleransı tamsayıyla | G-12 | ⏳ |

## Verilen kararlar

| Karar | Gerekçe |
|---|---|
| Belgeler Türkçe | `docs/plan/` Türkçe; kod, commit ve PR İngilizce |
| Tek branch, tek PR | Maddeler küçük; madde başına commit ayrı incelenebilir |
| Kalıcı kararlar DECISIONS'a yazılmaz, burada aday kalır | Dosya korumalı; kullanıcı işler |
| PROGRESS'e dokunulmaz | Bu koşu faz değil; canlı durum burada |

## Kullanıcıya kalanlar

- `package-policy.json`'daki `protectedPaths` yerelde hâlâ kaldırılmış durumda (PROGRESS devir notu: koşu bitince geri alınır).
- CRM-Nominal: 0.2.0 değil 0.3.0'a geçmeli. nuget.org'da 0.2.0'ı "deprecated" işaretlemek yayın sahibinin işi.

## Günlük (UTC)

- 21:57 Başladı. 5 saatlik limit %92 dolu (23:50'de sıfırlanır), haftalık %22. O zamana kadar yalnız ucuz işler.
- 22:05 Birinci geçiş ve bu plan yazıldı.
