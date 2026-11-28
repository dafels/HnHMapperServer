// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// QueryCompiler.PrecompileQuery from dotnet/efcore v10.0.11 (src/EFCore/Query/Internal/QueryCompiler.cs), switched to
// the patched ExpressionTreeFuncletizer in this folder. PrecompileQuery only runs while the EF tools precompile
// queries, so replacing it on the design-time context changes nothing at run time. See ../README.md.

using Microsoft.EntityFrameworkCore.Query.Internal;

namespace HnHMapperServer.DesignTime.EfCorePatches;

public sealed class PrecompilingQueryCompiler(
    IQueryContextFactory queryContextFactory,
    ICompiledQueryCache compiledQueryCache,
    ICompiledQueryCacheKeyGenerator compiledQueryCacheKeyGenerator,
    IDatabase database,
    IDiagnosticsLogger<DbLoggerCategory.Query> logger,
    ICurrentDbContext currentContext,
    IEvaluatableExpressionFilter evaluatableExpressionFilter,
    IModel model)
    : QueryCompiler(
        queryContextFactory,
        compiledQueryCache,
        compiledQueryCacheKeyGenerator,
        database,
        logger,
        currentContext,
        evaluatableExpressionFilter,
        model)
{
    private readonly Type _contextType = currentContext.Context.GetType();

    public override Expression<Func<QueryContext, TResult>> PrecompileQuery<TResult>(Expression query, bool async)
    {
        var queryContext = queryContextFactory.Create();

        query = new ExpressionTreeFuncletizer(model, evaluatableExpressionFilter, _contextType, generateContextAccessors: false, logger)
            .ExtractParameters(query, queryContext.Parameters, parameterize: true, clearParameterizedValues: true, precompiledQuery: true);

        return database.CompileQueryExpression<TResult>(query, async);
    }
}
