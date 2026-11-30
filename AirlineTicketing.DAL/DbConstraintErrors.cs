using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace AirlineTicketing.DAL;

/// <summary>
/// Chuẩn hóa việc nhận diện lỗi vi phạm ràng buộc duy nhất (unique index / unique constraint)
/// cho cả PostgreSQL (môi trường Docker mặc định của nhóm) và SQL Server (chạy local nhẹ máy).
/// </summary>
public static class DbConstraintErrors
{
    public static bool IsUniqueViolation(DbUpdateException exception, string constraintName)
    {
        if (exception.InnerException is PostgresException pgException)
        {
            return pgException.SqlState == PostgresErrorCodes.UniqueViolation
                && string.Equals(pgException.ConstraintName, constraintName, StringComparison.Ordinal);
        }

        if (exception.InnerException is SqlException sqlException)
        {
            // SQL Server: 2601 = Cannot insert duplicate key row in object with unique index
            //             2627 = Violation of UNIQUE KEY / PRIMARY KEY constraint
            return sqlException.Number is 2601 or 2627
                && sqlException.Message.Contains(constraintName, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }
}
