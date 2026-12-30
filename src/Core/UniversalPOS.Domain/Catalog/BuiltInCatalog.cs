namespace UniversalPOS.Domain.Catalog;

/// <summary>
/// Starter lists for a Philippine sari-sari store, grocery or agrivet store (Sprint 08b). Seeded once with fixed IDs;
/// users hide what they don't sell and add their own. Brand names are trademarks of their owners, used only as labels.
/// </summary>
public static class BuiltInCatalog
{
    /// <summary>Top-level categories with optional sub-categories.</summary>
    public static IReadOnlyList<(string Name, string[] Children)> Categories { get; } =
    [
        ("Rice and grains", ["Rice", "Corn grits", "Glutinous rice"]),
        ("Canned goods", ["Canned fish", "Canned meat", "Canned fruit and vegetables"]),
        ("Noodles and pasta", ["Instant noodles", "Pasta", "Bihon and canton"]),
        ("Coffee, tea and chocolate drinks", []),
        ("Milk", ["Powdered milk", "Evaporated and condensed milk", "Ready-to-drink milk"]),
        ("Beverages", ["Soft drinks", "Juice", "Bottled water", "Energy drinks"]),
        ("Snacks", ["Chips", "Biscuits and crackers", "Candy and chocolates", "Bread"]),
        ("Condiments and sauces", ["Soy sauce and vinegar", "Ketchup and sauces", "Seasoning and spices"]),
        ("Cooking oil, sugar and salt", []),
        ("Frozen and chilled", ["Hotdogs and processed meat", "Eggs"]),
        ("Baking and spreads", []),
        ("Personal care", ["Soap", "Shampoo and conditioner", "Toothpaste and oral care", "Deodorant", "Feminine care", "Baby care"]),
        ("Household and laundry", ["Detergent", "Fabric conditioner", "Dishwashing", "Cleaning", "Insect control"]),
        ("Cigarettes and lighters", []),
        ("Alcoholic drinks", []),
        ("School and office supplies", []),
        ("Medicine (OTC)", []),
        ("Load and e-services", []),
        ("Animal feeds", ["Hog feeds", "Poultry feeds", "Gamefowl feeds", "Dog and cat food", "Fish feeds"]),
        ("Veterinary products", ["Vitamins and supplements", "Dewormers", "Antibiotics", "Vaccines"]),
        ("Seeds and planting", []),
        ("Fertilizers", []),
        ("Pesticides and herbicides", []),
        ("Farm supplies and tools", []),
    ];

    /// <summary>Common brands, grouped only for maintenance; all are seeded as one flat list.</summary>
    public static IReadOnlyList<string> Brands { get; } =
    [
        // Noodles, canned and grocery
        "Lucky Me!", "Payless", "Nissin", "Quickchow", "Mama Sita's", "Royal", "Fiesta", "El Real",
        "Ligo", "Mega Sardines", "555", "Young's Town", "Argentina", "CDO", "Purefoods", "Swift",
        "Libby's", "Century Tuna", "San Marino", "Spam", "Ma Ling", "Del Monte", "Dole", "Hunt's", "UFC", "Jufran",
        "Clara Ole", "Datu Puti", "Silver Swan", "Marca Piña", "Rufina", "Knorr", "Maggi", "Ajinomoto",
        "Aji-Ginisa", "McCormick", "Magnolia", "Minola", "Baguio Oil", "Spring", "Jolly",
        "Lady's Choice", "Best Foods", "Eden", "Star Margarine", "Dari Creme", "Lily's", "Skippy", "Nutella",
        "Gardenia", "Pinoy Tasty", "Tender Juicy", "Highlands", "Bounty Fresh",
        // Coffee, milk and drinks
        "Nescafé", "Kopiko", "Great Taste", "Café Puro", "San Mig Coffee", "Blend 45", "Milo", "Ovaltine", "Energen",
        "Swiss Miss", "Bear Brand", "Birch Tree", "Alaska", "Nido", "Anchor", "Bonna", "Promil", "Lactum", "Enfagrow",
        "Cowhead", "Selecta", "Nestlé", "Carnation", "Angel", "Jersey", "Liberty", "Coca-Cola", "Sprite", "Royal Tru",
        "Pepsi", "7 Up", "Mountain Dew", "Mirinda", "RC Cola", "Sarsi", "C2", "Zesto", "Tang", "Eight O'Clock", "Nestea",
        "Minute Maid", "Wilkins", "Nature's Spring", "Absolute", "Summit", "Cobra", "Sting", "Gatorade",
        "Pocari Sweat", "Yakult", "Vitamilk",
        // Snacks and sweets
        "Jack 'n Jill", "Piattos", "Nova", "Chippy", "Roller Coaster", "Mr. Chips", "V-Cut", "Oishi", "Ridges",
        "Clover Chips", "Leslie's", "Boy Bawang", "Granny Goose", "Tortillos", "Lay's", "Pringles", "Rebisco",
        "Skyflakes", "M.Y. San", "Fita", "Hansel", "Magic Flakes", "Cream-O", "Presto", "Choco Mucho",
        "Cloud 9", "Hany", "Nips", "Goya", "Flat Tops", "Haw Flakes", "Mentos", "Halls", "Maxx",
        "Stork", "Kitkat", "Toblerone", "Lala", "Dewberry", "Fudgee Barr", "Oreo",
        "Muncher", "Happy Peanuts", "Ding Dong", "Growers",
        // Personal care
        "Safeguard", "Palmolive", "Dove", "Lux", "Bioderm", "Silka", "Likas Papaya", "Kojie San", "Johnson's",
        "Cream Silk", "Sunsilk", "Rejoice", "Head & Shoulders", "Pantene", "Clear", "TRESemmé", "Colgate",
        "Close-Up", "Hapee", "Sensodyne", "Aquafresh", "Oral-B", "Rexona", "Nivea", "Belo", "Gillette", "Modess",
        "Whisper", "Charmee", "Sisters", "EQ", "Pampers", "Huggies", "MamyPoko", "Lampein", "Tiny Buds",
        "Green Cross", "Casino", "Efficascent", "White Flower", "Tiger Balm", "Vicks", "Biogesic", "Neozep",
        "Bioflu", "Decolgen", "Alaxan", "Medicol", "Kremil-S", "Diatabs", "Tempra", "Solmux", "Enervon", "Cherifer",
        "Ceelin", "Myra E", "Poten-Cee",
        // Household and laundry
        "Surf", "Tide", "Ariel", "Breeze", "Champion", "Pride", "Wings", "Calla", "Bonux", "Downy", "Del",
        "Joy", "Axion", "Zonrox", "Domex", "Mr. Muscle", "Lysol", "Baygon", "Off!",
        "Katol", "Raid", "Glade", "Scott", "Eveready", "Energizer", "Panasonic",
        // Cigarettes, alcohol, supplies
        "Marlboro", "Fortune", "Hope", "Mighty", "Winston", "Philip Morris", "Bic", "Clipper",
        "San Miguel", "Red Horse", "Tanduay", "Emperador", "Ginebra San Miguel", "Gran Matador", "Alfonso",
        "Fundador", "Colt 45", "Smirnoff", "Mongol", "Pilot", "HBW", "Panda", "Veco", "Orions",
        // Rice
        "Dinorado", "Sinandomeng", "Doña Maria",
        // Feeds and agrivet
        "B-MEG", "Pigrolac", "Integra", "Thunderbird", "Sagupaan", "Robina Farms",
        "Vitarich", "Purina", "Cargill", "Pilmico", "Santeh", "Pedigree", "Whiskas",
        "Vitality", "Aozi", "Unahco", "Bayer", "Elanco",
        "Zoetis", "MSD Animal Health", "Boehringer Ingelheim", "Univet", "Vetracin",
        "East-West Seed", "Ramgo", "Allied Botanical",
        "Yara", "Atlas Fertilizer", "Bayer CropScience", "Syngenta", "BASF",
    ];

    private static readonly HashSet<string> BrandNames = new(Brands, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> CategoryNames = new(Categories.SelectMany(c => c.Children.Prepend(c.Name)), StringComparer.OrdinalIgnoreCase);

    /// <summary>The names above: what a store sells, so other services don't offer the ones nobody uses.</summary>
    public static IReadOnlySet<string> NamesOf(bool brands) => brands ? BrandNames : CategoryNames;

    /// <summary>Units added on top of <see cref="DefaultUnits"/>.</summary>
    public static IReadOnlyList<(string Code, string Name, int DecimalPlaces)> ExtraUnits { get; } =
    [
        ("SACHET", "Sachet", 0),
        ("ROLL", "Roll", 0),
        ("REAM", "Ream", 0),
        ("PAIR", "Pair", 0),
        ("SET", "Set", 0),
        ("M", "Metre", 2),
        ("GAL", "Gallon", 2),
        ("JAR", "Jar", 0),
        ("POUCH", "Pouch", 0),
        ("CUP", "Cup", 0),
        ("TIE", "Tie", 0),
        ("BAG", "Bag", 0),
        ("STICK", "Stick", 0),
        ("BAR", "Bar", 0),
        ("TUBE", "Tube", 0),
        ("CARTON", "Carton", 0),
        ("PAIL", "Pail", 0),
        ("VIAL", "Vial", 0),
        ("TABLET", "Tablet", 0),
        ("CAPSULE", "Capsule", 0),
        ("SHEET", "Sheet", 0),
        ("SLICE", "Slice", 0),
        ("GANTA", "Ganta", 2),

        // Food service (Sprint 08e)
        ("ORDER", "Order (serving)", 0),
        ("HALF", "Half order", 0),
        ("PLATE", "Plate", 0),
        ("BOWL", "Bowl", 0),
        ("GLASS", "Glass", 0),
    ];
}
