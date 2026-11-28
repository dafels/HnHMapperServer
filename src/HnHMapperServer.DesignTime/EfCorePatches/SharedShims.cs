// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// The few members of EF's internal shared sources (src/Shared/Check.cs, src/Shared/SharedTypeExtensions.cs, v10.0.11)
// that the copied files in this folder use. EF compiles those sources into each of its assemblies as internal types,
// so the copies need their own.

using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace HnHMapperServer.DesignTime.EfCorePatches;

internal static class Check
{
    [Conditional("DEBUG")]
    public static void DebugAssert([DoesNotReturnIf(false)] bool condition, string message = "")
    {
        if (!condition)
        {
            throw new UnreachableException($"Check.DebugAssert failed: {message}");
        }
    }
}

internal static class EnumerableMethods
{
    private static readonly MethodInfo[] All =
        typeof(Enumerable).GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly);

    public static MethodInfo Contains { get; } = Generic(nameof(Enumerable.Contains), 2);

    public static MethodInfo SequenceEqual { get; } = Generic(nameof(Enumerable.SequenceEqual), 2);

    // Same contract as EF's: the non-generic overload for the element type when one exists (Min(IEnumerable<int>)),
    // otherwise the generic Min<TSource>(IEnumerable<TSource>) definition.
    public static MethodInfo GetMinWithoutSelector(Type type) => WithoutSelector(nameof(Enumerable.Min), type);

    public static MethodInfo GetMaxWithoutSelector(Type type) => WithoutSelector(nameof(Enumerable.Max), type);

    private static MethodInfo Generic(string name, int parameterCount)
        => All.Single(m => m.Name == name
            && m.IsGenericMethodDefinition
            && m.GetGenericArguments().Length == 1
            && m.GetParameters().Length == parameterCount);

    private static MethodInfo WithoutSelector(string name, Type type)
        => All.SingleOrDefault(m => m.Name == name
                && !m.IsGenericMethod
                && m.GetParameters() is [var p]
                && p.ParameterType == typeof(IEnumerable<>).MakeGenericType(type))
            ?? All.Single(m => m.Name == name
                && m.IsGenericMethodDefinition
                && m.GetGenericArguments().Length == 1
                && m.GetParameters() is [var p]
                && p.ParameterType.IsGenericType
                && p.ParameterType.GetGenericTypeDefinition() == typeof(IEnumerable<>));
}

internal static class SharedTypeExtensions
{
    public static Type UnwrapNullableType(this Type type)
        => Nullable.GetUnderlyingType(type) ?? type;

    public static bool IsAnonymousType(this Type type)
        => type.Name.StartsWith("<>", StringComparison.Ordinal)
            && type.GetCustomAttributes(typeof(CompilerGeneratedAttribute), inherit: false).Length > 0
            && type.Name.Contains("AnonymousType");

    public static Type GetSequenceType(this Type type)
        => type.TryGetSequenceType() ?? throw new ArgumentException($"The type {type.Name} does not represent a sequence");

    private static Type? TryGetSequenceType(this Type type)
        => type.TryGetElementType(typeof(IEnumerable<>))
            ?? type.TryGetElementType(typeof(IAsyncEnumerable<>));

    private static Type? TryGetElementType(this Type type, Type interfaceOrBaseType)
    {
        if (type.IsGenericTypeDefinition)
        {
            return null;
        }

        Type? singleImplementation = null;
        foreach (var implementation in type.GetGenericTypeImplementations(interfaceOrBaseType))
        {
            if (singleImplementation == null)
            {
                singleImplementation = implementation;
            }
            else
            {
                singleImplementation = null;
                break;
            }
        }

        return singleImplementation?.GenericTypeArguments.FirstOrDefault();
    }

    private static IEnumerable<Type> GetGenericTypeImplementations(this Type type, Type interfaceOrBaseType)
    {
        if (type.IsGenericTypeDefinition)
        {
            yield break;
        }

        var baseTypes = interfaceOrBaseType.IsInterface ? type.GetInterfaces() : type.GetBaseTypes();
        foreach (var baseType in baseTypes)
        {
            if (baseType.IsGenericType && baseType.GetGenericTypeDefinition() == interfaceOrBaseType)
            {
                yield return baseType;
            }
        }

        if (type.IsGenericType && type.GetGenericTypeDefinition() == interfaceOrBaseType)
        {
            yield return type;
        }
    }

    private static IEnumerable<Type> GetBaseTypes(this Type type)
    {
        for (var current = type.BaseType; current != null; current = current.BaseType)
        {
            yield return current;
        }
    }
}
