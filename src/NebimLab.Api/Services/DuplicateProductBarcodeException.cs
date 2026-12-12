namespace NebimLab.Api.Services;

internal sealed class DuplicateProductBarcodeException(Exception? innerException = null)
    : Exception("Bu barkod başka bir üründe kullanılıyor.", innerException)
{
}
