using System.Reflection;
using Xpleria.Xraypro.Core;
using Xpleria.Xraypro.Mti;
using Xpleria.Xraypro.Ppi;
using Xpleria.Xraypro.Sar;
using Xpleria.Xraypro.Weather;

namespace Xpleria.Xraypro.Guide.Tests;

// This project refers to every module, so it can look at the products of all of them.
public sealed class ProductTypeTests
{
    private static readonly Assembly[] Products =
        [typeof(SarImager).Assembly, typeof(MtiRadar).Assembly, typeof(PpiRadar).Assembly, typeof(WeatherRadar).Assembly];

    // What the asynchronous methods of a radar give, without the task around it.
    private static IEnumerable<(string Method, Type Result)> Results() =>
        from assembly in Products
        from type in assembly.GetExportedTypes()
        where type.IsClass && type.GetConstructors().Any(c => c.GetParameters().Any(p => p.ParameterType.IsInterface))
        from method in type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
        where method.ReturnType.IsGenericType
            && (method.ReturnType.GetGenericTypeDefinition() == typeof(Task<>)
                || method.ReturnType.GetGenericTypeDefinition() == typeof(ValueTask<>))
        select ($"{type.Name}.{method.Name}", method.ReturnType.GetGenericArguments()[0]);

    [Fact]
    public void EveryResultOfAProductIsARadarProduct()
    {
        var results = Results().ToList();

        // An area is not a product yet, and an image written to a sink has its information as the result.
        Type[] others = [typeof(Resolved<SarArea>), typeof(ProductInfo)];
        Assert.All(
            results.Where(r => !others.Contains(r.Result)),
            r => Assert.True(typeof(IRadarProduct).IsAssignableFrom(r.Result), $"{r.Method} gives {r.Result.Name}"));
        Assert.Equal(
            new[] { typeof(MtiScan), typeof(SarImage), typeof(SpokeSet) },
            results.Select(r => r.Result).Where(typeof(IRadarProduct).IsAssignableFrom).Distinct().OrderBy(t => t.Name, StringComparer.Ordinal));
        Assert.Equal(Products.Length, results.Where(r => typeof(IRadarProduct).IsAssignableFrom(r.Result))
            .Select(r => r.Method.Split('.')[0]).Distinct().Count());
    }

    [Fact]
    public void NoProductNamesAMapObject()
    {
        var seen = new HashSet<Type>();
        var open = new Queue<Type>(Products.SelectMany(a => a.GetExportedTypes())
            .Where(typeof(IRadarProduct).IsAssignableFrom).Append(typeof(SpokeSet)));
        while (open.TryDequeue(out Type? type))
        {
            if (!seen.Add(type))
            {
                continue;
            }

            Assert.NotEqual(typeof(FeatureId), type);
            IEnumerable<Type> held = type.GetInterfaces()
                .Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                .SelectMany(i => i.GetGenericArguments());
            foreach (Type part in type.GetGenericArguments().Concat(held).Append(type.GetElementType()!).OfType<Type>())
            {
                open.Enqueue(part);
            }

            if (type.Assembly.GetName().Name!.StartsWith("Xpleria.", StringComparison.Ordinal))
            {
                foreach (PropertyInfo property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
                {
                    open.Enqueue(property.PropertyType);
                }
            }
        }

        // The walk got through lists, options and nested types.
        Assert.Contains(typeof(Plot), seen);
        Assert.Contains(typeof(Spoke), seen);
        Assert.Contains(typeof(DataCredit), seen);
        Assert.Contains(typeof(GeoPoint), seen);
    }
}
