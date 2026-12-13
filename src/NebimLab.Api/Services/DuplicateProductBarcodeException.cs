using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using NebimLab.Api.Data;

namespace NebimLab.Api.Services;

internal sealed class DuplicateProductBarcodeException(Exception? innerException = null)
    : Exception("Bu barkod başka bir üründe kullanılıyor.", innerException)
{
    internal static bool Matches(DbUpdateException exception) =>
        exception.InnerException is SqlException sqlException &&
        sqlException.Errors.Cast<SqlError>().Any(error =>
            error.Number is 2601 or 2627 &&
            error.Message.Contains($"'{AppDbContext.ProductBarcodeIndexName}'", StringComparison.Ordinal));
}
