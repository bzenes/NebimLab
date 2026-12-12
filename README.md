# NebimLab

NebimLab, ürün kataloğu, stok ve sipariş senaryoları üzerinden profesyonel C# ve .NET backend geliştirmeyi öğretmek için kullanılan bir eğitim ve portföy projesidir. Nebim V3, ileride ele alınabilecek entegrasyon senaryolarından biridir.

## Proje yapısı

- `src/NebimLab.Api` — ASP.NET Core Web API ve EF Core altyapısı. Ürün akışı `IProductService` üzerinden çalışır. Sipariş altyapısı `EfOrderStore` üzerinden mevcut `AppDbContext` ve migration geçmişini kullanır.
- `src/NebimLab.Application` — Sipariş oluşturma, idempotency ve stok rezervasyonu kullanım senaryoları. Veri erişimi için sipariş akışına özgü `IOrderStore` arayüzünü tanımlar.
- `src/NebimLab.Domain` — Sipariş modeli, durum geçişleri ve rezervasyonun tamamlanma süresi. HTTP ve EF Core bağımlılığı yoktur.
- `tests/NebimLab.Api.Tests` — xUnit domain ve mapping birim testleri, EF Core ve HTTP entegrasyon testleri. Veritabanı testleri sentetik veri ve teste özel SQLite in-memory veritabanı kullanır.
- [AGENTS.md](AGENTS.md) — Geliştirme kuralları, aşamalı yol haritası ve teknik borçlar.

## Yerel geliştirme

SDK hedefi .NET 10'dur. Windows üzerinde yerel SQL Server geliştirme bağlantısını Git kapsamı dışındaki `src/NebimLab.Api/appsettings.Development.json` dosyasında `ConnectionStrings:DefaultConnection` anahtarıyla yapılandırın. Gerçek bağlantı bilgilerini depoya eklemeyin.

```powershell
dotnet build NebimLab.sln
dotnet test NebimLab.sln
dotnet run --project src/NebimLab.Api --launch-profile https
```

Swagger UI, Development ortamında `/swagger` yolundadır. Ürün CRUD ve hata yanıtı örnekleri [NebimLab.Api.http](src/NebimLab.Api/NebimLab.Api.http) dosyasındadır. Örnek yazma isteklerini yetkilendirilmiş bir test veritabanında çalıştırın.

## Mevcut durum

Ürün CRUD, DTO mapping, merkezi `ProblemDetails` hata yanıtları, FluentValidation ve barkod çakışmasına verilen `409` yanıtı mevcut. `AddUniqueProductBarcode` migration'ı geliştirme SQL Server veritabanına uygulandı. Barkod sütunu `nvarchar(50) NOT NULL` ve unique index ile korunuyor.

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
