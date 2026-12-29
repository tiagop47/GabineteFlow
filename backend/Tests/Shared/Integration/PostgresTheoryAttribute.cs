namespace GabineteFlow.Tests.Integration;

public sealed class PostgresTheoryAttribute : TheoryAttribute
{
    public PostgresTheoryAttribute()
    {
        if (string.IsNullOrWhiteSpace(TestPostgres.ConnectionString))
        {
            Skip = "Configure GABINETEFLOW_TEST_POSTGRES.";
        }
    }
}
