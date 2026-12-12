# NebimLab

NebimLab, ürün kataloğu, stok hareketleri, sipariş ve stok rezervasyonunu yöneten bir .NET 10 Web API uygulamasıdır. Nebim V3 entegrasyonu yol haritasındadır.

## Proje yapısı

- `src/NebimLab.Api` — ASP.NET Core Web API ve EF Core altyapısı. Ürün akışı `IProductService` üzerinden çalışır. Sipariş altyapısı `EfOrderStore` üzerinden mevcut `AppDbContext` ve migration geçmişini kullanır.
- `src/NebimLab.Application` — Sipariş oluşturma, idempotency ve stok rezervasyonu kullanım senaryoları. Veri erişimi için sipariş akışına özgü `IOrderStore` arayüzünü tanımlar.
- `src/NebimLab.Domain` — Sipariş modeli, durum geçişleri ve rezervasyonun tamamlanma süresi. HTTP ve EF Core bağımlılığı yoktur.
- `tests/NebimLab.Api.Tests` — xUnit domain ve mapping birim testleri, EF Core ve HTTP entegrasyon testleri. Veritabanı testleri sentetik veri ve teste özel SQLite in-memory veritabanı kullanır.

## Yerel geliştirme

SDK hedefi .NET 10'dur. Windows üzerinde yerel SQL Server geliştirme bağlantısını Git kapsamı dışındaki `src/NebimLab.Api/appsettings.Development.json` dosyasında `ConnectionStrings:DefaultConnection` anahtarıyla yapılandırın. Gerçek bağlantı bilgilerini depoya eklemeyin.

```powershell
dotnet build NebimLab.sln
dotnet test NebimLab.sln
dotnet run --project src/NebimLab.Api --launch-profile https
```

Swagger UI, Development ortamında `/swagger` yolundadır. Ürün CRUD ve hata yanıtı örnekleri [NebimLab.Api.http](src/NebimLab.Api/NebimLab.Api.http) dosyasındadır. Örnek yazma isteklerini yetkilendirilmiş bir test veritabanında çalıştırın.

## Kimlik doğrulama

API, JWT Bearer erişim token'ı bekler. Geçerli kimliği olmayan istekler `401`, gerekli rolü bulunmayan kimlikler `403` alır. İki hata da `ProblemDetails` biçimindedir.

| İşlem | Roller |
|---|---|
| Ürün ve kategori okuma | `Admin`, `Warehouse`, `Sales`, `ReadOnly` |
| Ürün ve kategori yazma | `Admin` |
| Stok hareketi okuma ve yazma | `Admin`, `Warehouse` |
| Sipariş okuma | `Admin`, `Warehouse`, `Sales` |
| Sipariş oluşturma ve iptal | `Admin`, `Sales` |
| Sipariş tamamlama | `Admin`, `Warehouse` |

Yerel geliştirmede, çözüm kökünden aşağıdaki komutla bir saatlik test token'ı üretin. Art arda farklı roller denenecekse `--role` değerini değiştirin.

```powershell
dotnet user-jwts create --project src/NebimLab.Api/NebimLab.Api.csproj --role Admin --valid-for 1h --output token
```

Uygulama açıksa yeniden başlatın. Swagger'da **Authorize** düğmesine tıklayıp token'ı yapıştırın. Visual Studio `.http` örnekleri için token'ı aynı projenin **Kullanıcı Gizli Dizilerini Yönet** bölümünde `NebimLab:HttpClientToken` anahtarına ekleyip HTTP düzenleyicisinde `local` ortamını seçin. Token değerini kaynak dosyalarda saklamayın.

Dağıtımda `Authentication__Schemes__Bearer__Authority` ve `Authentication__Schemes__Bearer__Audience` ayarlarını güvenilen HTTPS OpenID Connect sağlayıcısına ve bu API'nin hedef kitlesine göre yapılandırın. Sağlayıcı `sub` ve rol claim'lerini içeren, RS256 veya ES256 imzalı erişim token'ları vermelidir. API kullanıcı parolası saklamaz ve token üretmez. Üretim sağlayıcısıyla entegrasyon ve nesne bazında sipariş sahipliği ayrıca ele alınır. CVE-2026-128145 nedeniyle dağıtım ortamında .NET 10.0.16 veya sonraki bir güvenlik yaması kullanın.

## Mevcut durum

Ürün CRUD, DTO mapping, merkezi `ProblemDetails` hata yanıtları, FluentValidation ve barkod çakışmasına verilen `409` yanıtı mevcut. `AddUniqueProductBarcode` migration'ı geliştirme SQL Server veritabanına uygulandı. Barkod sütunu `nvarchar(50) NOT NULL` ve unique index ile korunuyor.

## Sağlık kontrolleri ve CI

- `GET /health/live` uygulamanın yanıt verdiğini kontrol eder.
- `GET /health/ready` veritabanı bağlantısını kontrol eder. Bağlantı başarısızsa `503` ve `Unhealthy` döner. İki uç nokta da token gerektirmez ve bağlantı ayrıntılarını yanıta eklemez.
- JSON istek logları HTTP metodu, rota şablonu, durum kodu, süre ve trace kimliğini içerir. Yanıttaki `X-Trace-Id` ile ilgili kayıt bulunabilir.
- ASP.NET Core'un `Microsoft.AspNetCore.Hosting` meter'ı `http.server.request.duration` ölçümünü yayımlar. Durum koduna göre istek sayısı ve hata oranı bu ölçümden çıkarılabilir. Yerel inceleme için `dotnet-counters monitor --process-id <pid> --counters Microsoft.AspNetCore.Hosting` kullanılabilir.

GitHub Actions, `main` dalına push ve bu dala açılan pull request'lerde .NET 10 ile restore, Release derleme ve izole testleri çalıştırır. İş akışı geliştirme SQL Server'ına veya gizli yapılandırmaya ihtiyaç duymaz. [.github/workflows/ci.yml](.github/workflows/ci.yml)

## Ürün listeleme

`GET /api/products?name=lamp&barcode=LIGHT-&inStock=true&sortBy=price&sortDirection=desc&page=1&pageSize=20`

| Parametre | Davranış |
|---|---|
| `name` | Ürün adında geçen metni arar. |
| `barcode` | Barkodun başlangıcını arar. |
| `inStock` | `true` pozitif stok, `false` sıfır stok. Parametre yoksa iki durum da listelenir. |
| `sortBy` | `id`, `name`, `barcode`, `price`, `stockQuantity`. Varsayılan `id`. |
| `sortDirection` | `asc` veya `desc`. Varsayılan `asc`. Eşit sıralama değerlerinde önce küçük `Id` gelir. |
| `page`, `pageSize` | Sayfalar 1'den başlar. Varsayılan boyut 20, izin verilen aralık 1–100. |

Filtreler birlikte uygulanır. Metin karşılaştırmaları veritabanının kurallarını izler. Yanıt gövdesi ürün dizisidir. `X-Page`, `X-Page-Size` ve `X-Total-Count` başlıkları sayfa bilgisini ve filtrelenmiş toplam kayıt sayısını verir. Eşleşme yoksa veya sayfa toplamın dışındaysa `200` ve boş dizi döner. Geçersiz sorgu parametreleri `400 ProblemDetails` döndürür.

## Kategoriler ve stok hareketleri

- `POST /api/categories` kategoriyi oluşturur, `GET /api/categories/{id}` ayrıntısını döndürür. Ürün oluşturma ve PUT gövdesinde `categoryId` isteğe bağlıdır. PUT tam güncellemedir ve alan eksikse veya `null` ise kategori bağlantısını kaldırır. Ürün listesi `categoryId` ile filtrelenebilir.
- `POST /api/products/{id}/stock-movements` pozitif `quantityDelta` ile stok girişi, negatif değer ile stok çıkışı kaydeder. Sıfır `400`, sonuç negatifse veya tam sayı sınırını aşıyorsa `409` döner. PUT ile stok değişiklikleri ve pozitif ilk stok da geçmişe eklenir.
- `GET /api/products/{id}/stock-movements` geçmişi en yeni kayıttan başlayarak döndürür. `pageSize` varsayılanı 20, üst sınırı 100. Sonraki sayfa için son kaydın `id` değerini `beforeId` olarak kullanın.
- Ürün silme, ürünü katalogdan kaldırır ve geçmişi korur. Arşivlenen ürüne yeni hareket eklenemez. Barkod yeni bir aktif üründe kullanılabilir.

`AddCategoriesAndStockMovements` migration'ı geliştirme veritabanına uygulandı. Mevcut pozitif stoklar açılış hareketi olarak kaydedildi.

## Sipariş ve stok rezervasyonu

- `POST /api/orders` en fazla 50 farklı ürün içeren bir sipariş alır. Her kalemde `productId` ve pozitif `quantity`, istek başlığında boş olmayan bir UUID biçiminde `Idempotency-Key` gönderilir. İlk istek `201`, aynı anahtar ve kalemlerle tekrar `200`, aynı anahtarla değişen içerik `409` döndürür.
- `GET /api/orders/{id}` siparişi ve sipariş anındaki birim fiyatları gösterir.
- `POST /api/orders/{id}/cancel` rezervasyonu serbest bırakır. `POST /api/orders/{id}/fulfill` rezervasyonu tamamlar. Tekrarlanan aynı durum komutu stokta ikinci bir değişiklik yapmaz. Tamamlanan ve iptal edilen siparişler arasında geçiş yapılamaz.
- Rezervasyon 15 dakika içinde tamamlanabilir. Süre dolduğunda sipariş tamamlanamaz ve stok iptal ile serbest bırakılabilir. Otomatik serbest bırakma arka plan işleri aşamasında eklenecek.
- Ürünlerde `stockQuantity` kullanılabilir stoktur. Rezervasyon kullanılabilir stoğu azaltır, iptal geri ekler, tamamlama ayrılmış stoğu tüketir. Aktif rezervasyonu olan ürün arşivlenemez.

`AddOrdersAndStockReservations` migration'ı geliştirme veritabanına uygulandı. Sipariş uç noktaları yerel Swagger üzerinden denenebilir.
