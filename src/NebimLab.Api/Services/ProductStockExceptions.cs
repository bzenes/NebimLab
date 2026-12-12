namespace NebimLab.Api.Services;

internal sealed class CategoryNotFoundException()
    : Exception("Kategori bulunamadı.");

internal sealed class InvalidStockBalanceException()
    : Exception("Kullanılabilir stok negatif olamaz ve rezervasyonlar dahil toplam stok 2.147.483.647 değerini aşamaz.");
