using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Aqsat.Infrastructure.Persistence;

/// <summary>
/// Distinguishes SQL Server unique-constraint / unique-index collisions (2601, 2627) from real
/// errors (FK violations, RLS rejections, NOT NULL errors) regardless of SQL Server's UI language.
/// </summary>
internal static class SqlExceptionHelper
{
    public static bool IsDuplicateKey(DbUpdateException ex)
    {
        for (Exception? current = ex.InnerException; current is not null; current = current.InnerException)
        {
            if (current is SqlException sqlEx)
            {
                return sqlEx.Number is 2601 or 2627;
            }
        }

        return false;
    }
}
