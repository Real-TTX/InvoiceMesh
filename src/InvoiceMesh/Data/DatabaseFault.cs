using Npgsql;

namespace InvoiceMesh.Data;

/// <summary>Tells a database that is away (a restart, a cut connection) from a statement that is wrong: the first is worth another try, and nobody's file is to blame for it.</summary>
public static class DatabaseFault
{
    public static bool IsAway(Exception? ex)
    {
        for (var e = ex; e is not null; e = e.InnerException)
        {
            if (e is PostgresException p ? p.IsTransient || p.SqlState is PostgresErrorCodes.AdminShutdown or PostgresErrorCodes.CrashShutdown : e is NpgsqlException)
            {
                return true;
            }
        }

        return false;
    }
}
