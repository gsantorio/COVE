#pragma warning disable EF1001 // The provider has a switch for this order, but it is all or nothing and would take sorted indexes away from columns that cannot be NULL.
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Query.SqlExpressions;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure.Internal;
using Npgsql.EntityFrameworkCore.PostgreSQL.Query.Internal;

namespace Cove.Data;

/// <summary>
/// A missing value sorts as the smallest one, as in .NET: first when ascending, last when descending. PostgreSQL does the opposite, so
/// "newest first" would begin with everything that has no time. Every sort on a column that can be NULL says so here.
/// </summary>
public sealed class NullOrderingSqlGeneratorFactory(QuerySqlGeneratorDependencies dependencies, IRelationalTypeMappingSource types, INpgsqlSingletonOptions options) : IQuerySqlGeneratorFactory
{
    public QuerySqlGenerator Create() => new Generator(dependencies, types, options);

    private sealed class Generator(QuerySqlGeneratorDependencies dependencies, IRelationalTypeMappingSource types, INpgsqlSingletonOptions options)
        : NpgsqlQuerySqlGenerator(dependencies, types, options.ReverseNullOrderingEnabled, options.PostgresVersion)
    {
        protected override System.Linq.Expressions.Expression VisitOrdering(OrderingExpression ordering)
        {
            var visited = base.VisitOrdering(ordering);
            if (ordering.Expression is not ColumnExpression { IsNullable: false }) Sql.Append(ordering.IsAscending ? " NULLS FIRST" : " NULLS LAST");
            return visited;
        }
    }
}
