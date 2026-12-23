using UniversalPOS.Domain.Catalog;

namespace UniversalPOS.App.Services.Ui;

/// <summary>The business a shared screen was opened for (<see cref="Routes.AreaParameter"/>); null shows the whole store.</summary>
public static class AreaQuery
{
    public static BusinessArea? AreaOf(this IDictionary<string, object> query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return query.TryGetValue(Routes.AreaParameter, out var value) && value is BusinessArea area ? area : null;
    }

    /// <summary>Parameters for a screen opened from another: the business goes along when there is one.</summary>
    public static Dictionary<string, object> With(BusinessArea? area, params (string Key, object Value)[] more)
    {
        ArgumentNullException.ThrowIfNull(more);
        var parameters = more.ToDictionary(m => m.Key, m => m.Value);
        if (area is { } a)
        {
            parameters[Routes.AreaParameter] = a;
        }

        return parameters;
    }

    /// <summary>"Stock on hand" or "Carinderia: stock on hand".</summary>
    public static string Heading(BusinessArea? area, string text)
    {
        ArgumentException.ThrowIfNullOrEmpty(text);
        return area is { } a ? $"{UniversalPOS.Application.Catalog.BusinessAreas.Title(a)}: {char.ToLowerInvariant(text[0])}{text[1..]}" : text;
    }
}
