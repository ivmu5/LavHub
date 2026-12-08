namespace LavHub;

internal enum CatalogCategory { All, Music, Control, Other }

internal static class CatalogFilter
{
    internal static CatalogCategory Category(AppSpec app) => app.Repository switch
    {
        "ivmu5/LavPulse" => CatalogCategory.Music,
        "ivmu5/LavOSC" => CatalogCategory.Control,
        _ => CatalogCategory.Other
    };

    internal static string Name(CatalogCategory category) => category switch
    {
        CatalogCategory.Music => "Музыка",
        CatalogCategory.Control => "Управление",
        CatalogCategory.Other => "Другое",
        _ => "Все приложения"
    };

    internal static bool Matches(AppSpec app, bool favorite, CatalogCategory category, bool onlyFavorites) =>
        (category == CatalogCategory.All || Category(app) == category) && (!onlyFavorites || favorite);
}
