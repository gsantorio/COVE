using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;

namespace Cove.Data;

/// <summary>
/// "Contains, whatever the letter case" for queries. The columns' own collation gives the same answer, but a hundred times slower on
/// a scan (measured on 20,000 names: 676 ms against 5 ms), so a search lowers both sides and compares the result.
/// </summary>
public static class Search
{
    public static bool Has(string? column, string text) => throw new InvalidOperationException("For queries only.");

    internal static void Map(ModelBuilder b) => b.HasDbFunction(typeof(Search).GetMethod(nameof(Has))!).HasTranslation(args =>
    {
        static SqlExpression Lower(SqlExpression e) => new SqlFunctionExpression("lower", [new CollateExpression(e, "pg_unicode_fast")], nullable: true, [true], typeof(string), e.TypeMapping);
        // The first character is position 1; 0 means the text is not there.
        return new SqlBinaryExpression(System.Linq.Expressions.ExpressionType.GreaterThan,
            new SqlFunctionExpression("strpos", [Lower(args[0]), Lower(args[1])], nullable: true, [true, true], typeof(int), IntMap),
            new SqlConstantExpression(0, IntMap), typeof(bool), BoolMap);
    });

    private static readonly Microsoft.EntityFrameworkCore.Storage.IntTypeMapping IntMap = new("integer");
    private static readonly Microsoft.EntityFrameworkCore.Storage.BoolTypeMapping BoolMap = new("boolean");
}
