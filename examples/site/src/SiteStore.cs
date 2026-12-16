using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace Lyn.Compiled;

/// <summary>
/// Thread-safe in-memory catalog, cart, and order store for Koto Tea &amp; Craft.
/// </summary>
public static class SiteStore
{
    private static readonly object _sync = new();
    private static readonly List<Dictionary<string, object?>> _catalog = new();
    private static readonly Dictionary<string, Dictionary<string, object?>> _bySku = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, int> _cart = new(StringComparer.Ordinal);
    private static readonly List<Dictionary<string, object?>> _orders = new();
    private static int _orderSeq = 1000;

    static SiteStore() => Reset();

    public static void Reset()
    {
        lock (_sync)
        {
            _catalog.Clear();
            _bySku.Clear();
            _cart.Clear();
            _orders.Clear();
            _orderSeq = 1000;

            AddProduct(
                "green-tea", "Shizuoka First-Flush Sencha", "tea", "Loose-Leaf Tea",
                "Shizuoka, Japan", "100g tin", 1450, "Spring Harvest", true, 28,
                "Vibrant steamed green tea with crisp umami and sweet meadow grass aroma.",
                "Harvested in early May along misty terraced hillsides near Mount Fuji. Lightly steamed for 35 seconds to preserve emerald needles, clean sweetness, and a lingering marine finish.",
                "Sweet snap pea, steamed spinach, yuzu zest",
                "4g per 180 ml at 75 C for 60 seconds (up to 3 infusions)",
                "#2f6f4e");
            AddProduct(
                "uji-matcha", "Uji Ceremonial Matcha", "tea", "Loose-Leaf Tea",
                "Uji, Kyoto", "40g caddy", 2800, "Stone-Milled", true, 16,
                "Shade-grown tencha stone-milled to a silky jade powder for usucha.",
                "Shaded under reed screens for 24 days prior to hand-picking, then slow-ground on granite mills at 30 grams per hour for vivid emerald crema and zero bitterness.",
                "Cacao butter, sweet almond, fresh cream",
                "2g sifted into 70 ml water at 78 C; whisk vigorously in a W motion",
                "#3f7d47");
            AddProduct(
                "black-tea", "Assam Estate Second-Flush", "tea", "Loose-Leaf Tea",
                "Upper Assam, India", "120g pouch", 1290, "Single Estate", false, 34,
                "Full-bodied golden-tip black tea with roasted malt and wildflower honey.",
                "Picked during the warm June second flush in the Brahmaputra valley. Rich amber liquor stands up beautifully to morning brewing, plain or with a splash of oat milk.",
                "Toasted malt, dried fig, dark caramel",
                "3g per 220 ml at 95 C for 3 to 4 minutes",
                "#8c4a27");
            AddProduct(
                "alishan-oolong", "Alishan High-Mountain Oolong", "tea", "Loose-Leaf Tea",
                "Chiayi, Taiwan", "75g tin", 2150, "1,400m Elevation", false, 19,
                "Rolled high-elevation oolong glowing with gardenia, white peach, and butter.",
                "Cultivated above the cloud line where cool afternoon mist concentrates leaf aromatics. Lightly oxidized to 18% and gently charcoal-rested for a luminous golden cup.",
                "White orchid, nectarine, sweet cream",
                "5g per 150 ml gaiwan at 90 C; 45s first steep, +15s thereafter",
                "#9a7b2c");
            AddProduct(
                "teapot", "Tokoname Clay Kyusu Teapot", "ceramics", "Ceramics",
                "Aichi, Japan", "280 ml", 5400, "Hand-Thrown", true, 9,
                "Unglazed iron-rich shudei clay teapot with built-in fine ceramic mesh.",
                "Wheel-thrown by a fourth-generation Tokoname potter. Mineral-dense clay naturally softens astringency in steamed green teas, while the ergonomic side handle offers effortless pours.",
                "Matte terracotta finish, precision dripless spout",
                "Rinse with warm water only; never use soap on unglazed clay",
                "#a8553a");
            AddProduct(
                "mug", "Shino Glaze Stoneware Mug", "ceramics", "Ceramics",
                "Mino, Japan", "340 ml", 2400, "Kiln Batch", true, 22,
                "Thick-walled stoneware mug with warm cream Shino crackle glaze.",
                "Reduction-fired to bring out subtle iron-fleck warmth along the rim. Designed with a balanced foot ring and rounded lip that keeps tea warm from first sip to last.",
                "Warm ivory crackle, toasted iron rim",
                "Dishwasher safe; hand-wash recommended to preserve patina",
                "#8d7b68");
            AddProduct(
                "kettle", "Nambu Cast-Iron Tetsubin", "ceramics", "Ceramics",
                "Morioka, Japan", "800 ml", 7800, "Heirloom", false, 6,
                "Sand-cast iron kettle with hobnail arare texture and enamel-lined interior.",
                "Crafted in traditional sand molds in Iwate Prefecture. Exceptional thermal mass holds boiling water steady for oolongs and black teas across long table sessions.",
                "Deep charcoal ironwork, folding wrought handle",
                "Dry thoroughly with residual heat after each use",
                "#374151");
            AddProduct(
                "chasen", "Takayama 100-Prong Bamboo Whisk", "tools", "Tea Tools",
                "Nara, Japan", "100 tines", 1950, "Hand-Carved", false, 25,
                "Single-piece golden bamboo chasen carved to whip fine matcha microfoam.",
                "Split and curled by hand from seasoned three-year-old bamboo in Takayama. High prong density rapidly aerates ceremonial matcha into a smooth, velvety suspension.",
                "Golden aged bamboo, cotton thread binding",
                "Soak tips in warm water 30 seconds before whisking; air-dry upright",
                "#78623d");
        }
    }

    private static void AddProduct(
        string sku, string name, string category, string categoryLabel,
        string origin, string weight, int priceCents, string badge, bool featured, int stock,
        string shortDesc, string about, string tastingNotes, string brewingGuide, string accentColor)
    {
        var p = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["sku"] = sku,
            ["name"] = name,
            ["category"] = category,
            ["categoryLabel"] = categoryLabel,
            ["origin"] = origin,
            ["weight"] = weight,
            ["priceCents"] = priceCents,
            ["priceFormatted"] = FormatCents(priceCents),
            ["badge"] = badge,
            ["featured"] = featured,
            ["stock"] = stock,
            ["shortDesc"] = shortDesc,
            ["about"] = about,
            ["tastingNotes"] = tastingNotes,
            ["brewingGuide"] = brewingGuide,
            ["accentColor"] = accentColor
        };
        _catalog.Add(p);
        _bySku[sku] = p;
    }

    public static string FormatCents(int cents) =>
        string.Format(CultureInfo.InvariantCulture, "${0:F2}", cents / 100.0);

    public static string OrEmpty(string? v) => v ?? "";

    public static List<Dictionary<string, object?>> Products()
    {
        lock (_sync) return _catalog.Select(p => new Dictionary<string, object?>(p, StringComparer.Ordinal)).ToList();
    }

    public static List<Dictionary<string, object?>> FeaturedProducts()
    {
        lock (_sync)
            return _catalog.Where(p => p["featured"] is true)
                .Select(p => new Dictionary<string, object?>(p, StringComparer.Ordinal)).ToList();
    }

    public static Dictionary<string, object?>? FindProduct(string? sku)
    {
        if (string.IsNullOrWhiteSpace(sku)) return null;
        lock (_sync)
            return _bySku.TryGetValue(sku.Trim(), out var p) ? new Dictionary<string, object?>(p, StringComparer.Ordinal) : null;
    }

    public static List<Dictionary<string, object?>> RelatedProducts(string? sku)
    {
        lock (_sync)
        {
            string key = (sku ?? "").Trim();
            string cat = _bySku.TryGetValue(key, out var cur) ? cur["category"]?.ToString() ?? "" : "";
            var outList = new List<Dictionary<string, object?>>();
            foreach (var p in _catalog)
            {
                if (Equals(p["sku"], key)) continue;
                if (Equals(p["category"], cat)) outList.Add(new Dictionary<string, object?>(p, StringComparer.Ordinal));
            }
            foreach (var p in _catalog)
            {
                if (outList.Count >= 3) break;
                if (Equals(p["sku"], key) || Equals(p["category"], cat)) continue;
                outList.Add(new Dictionary<string, object?>(p, StringComparer.Ordinal));
            }
            return outList.Take(3).ToList();
        }
    }

    public static List<Dictionary<string, object?>> CartItems()
    {
        lock (_sync)
        {
            var items = new List<Dictionary<string, object?>>();
            foreach (var kv in _cart)
            {
                if (!_bySku.TryGetValue(kv.Key, out var p) || kv.Value <= 0) continue;
                int priceCents = Convert.ToInt32(p["priceCents"]);
                int lineCents = priceCents * kv.Value;
                items.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["sku"] = p["sku"],
                    ["name"] = p["name"],
                    ["category"] = p["category"],
                    ["categoryLabel"] = p["categoryLabel"],
                    ["weight"] = p["weight"],
                    ["priceCents"] = priceCents,
                    ["priceFormatted"] = FormatCents(priceCents),
                    ["qty"] = kv.Value,
                    ["lineCents"] = lineCents,
                    ["lineFormatted"] = FormatCents(lineCents)
                });
            }
            return items;
        }
    }

    public static List<Dictionary<string, object?>> AddToCart(string? sku, int qty)
    {
        lock (_sync)
        {
            string key = (sku ?? "").Trim();
            if (!_bySku.ContainsKey(key)) throw new Lyn.LynErrors.HttpError("Unknown product SKU: " + sku, 404);
            int add = Math.Clamp(qty, 1, 20);
            int cur = _cart.GetValueOrDefault(key);
            _cart[key] = Math.Min(99, cur + add);
            return CartItems();
        }
    }

    public static List<Dictionary<string, object?>> SetCartQty(string? sku, int qty)
    {
        lock (_sync)
        {
            string key = (sku ?? "").Trim();
            if (!_bySku.ContainsKey(key)) return CartItems();
            if (qty <= 0) _cart.Remove(key);
            else _cart[key] = Math.Min(99, qty);
            return CartItems();
        }
    }

    public static List<Dictionary<string, object?>> RemoveFromCart(string? sku)
    {
        lock (_sync)
        {
            if (!string.IsNullOrWhiteSpace(sku)) _cart.Remove(sku.Trim());
            return CartItems();
        }
    }

    public static Dictionary<string, object?> Checkout(string? customerName, string? email, string? note)
    {
        lock (_sync)
        {
            var items = CartItems();
            if (items.Count == 0)
                throw new Lyn.LynErrors.HttpError("Your cart is empty. Add a tea or ceramic piece first.", 422);
            string cleanName = (customerName ?? "").Trim();
            string cleanEmail = (email ?? "").Trim();
            if (cleanName.Length < 2)
                throw new Lyn.LynErrors.HttpError("Please enter your full name (at least 2 characters).", 422);
            if (!cleanEmail.Contains('@') || !cleanEmail.Contains('.'))
                throw new Lyn.LynErrors.HttpError("Please enter a valid email address for your receipt.", 422);

            int subtotal = items.Sum(i => Convert.ToInt32(i["lineCents"]));
            int totalQty = items.Sum(i => Convert.ToInt32(i["qty"]));
            int shipping = subtotal >= 4500 ? 0 : 600;
            int total = subtotal + shipping;
            string orderId = "KOTO-" + Interlocked.Increment(ref _orderSeq);
            var order = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["orderId"] = orderId,
                ["customerName"] = cleanName,
                ["email"] = cleanEmail,
                ["note"] = (note ?? "").Trim(),
                ["itemCount"] = totalQty,
                ["subtotalFormatted"] = FormatCents(subtotal),
                ["shippingFormatted"] = shipping == 0 ? "Free" : FormatCents(shipping),
                ["totalFormatted"] = FormatCents(total),
                ["placedAt"] = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            };
            _orders.Add(order);
            _cart.Clear();
            return order;
        }
    }

    public static List<Dictionary<string, object?>> Orders()
    {
        lock (_sync) return _orders.Select(o => new Dictionary<string, object?>(o, StringComparer.Ordinal)).Reverse().ToList();
    }

    public static Dictionary<string, object?> Stats()
    {
        lock (_sync)
        {
            var items = CartItems();
            int count = items.Sum(i => Convert.ToInt32(i["qty"]));
            int subtotal = items.Sum(i => Convert.ToInt32(i["lineCents"]));
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["products"] = _catalog.Count,
                ["cartCount"] = count,
                ["cartSubtotal"] = FormatCents(subtotal),
                ["ordersPlaced"] = _orders.Count
            };
        }
    }
}
