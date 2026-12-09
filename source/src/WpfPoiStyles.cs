using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace ScumMiniMap
{
    internal enum PoiStyleKind
    {
        Classic = 0, Badge = 1, Tactical = 2, Pin = 3, Minimal = 4
    }

    internal enum PoiGrouping
    {
        None = 0, SameType = 1, All = 2
    }

    internal sealed class PoiKind
    {
        internal int CategoryId;
        internal string Family;
        internal string Icon;
        internal int Tier;
    }

    internal static class WpfPoiStyles
    {
        internal static readonly string[] Ids = { "Classic", "Badge", "Tactical", "Pin", "Minimal" };
        internal const PoiStyleKind Default = PoiStyleKind.Badge;

        private const string FallbackIcon = "map-pin";
        private const int CacheLimit = 2048;
        private const uint White = 0xFFFFFFFF;
        private const uint BadgeEdge = 0xFF0E1412;
        private const uint DarkEdge = 0xFF0B100E;
        private const uint TacticalFill = 0xEB0F1513;
        private const uint OtherColor = 0xFF93A4B5;
        private const uint OutpostColor = 0xFFF5B83D;
        private const uint PoiColor = 0xFFE8ECEF;
        private const uint RadiationColor = 0xFFE8D53A;

        private static readonly object Gate = new object();
        private static readonly Point Origin = new Point(0, 0);
        private static readonly Typeface CountFace = new Typeface(
            new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);

        private static readonly Dictionary<string, uint> Palette =
            new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase)
            {
                { "mil", 0xFFE5484D }, { "out", OutpostColor }, { "poi", PoiColor },
                { "med", 0xFF2FBF71 }, { "veh", 0xFFFF8A3D }, { "bld", 0xFF4C9AFF },
                { "wat", 0xFF38C6E8 }, { "crop", 0xFF8BD450 }, { "mat", 0xFFC9A46E },
                { "qst", 0xFFA57CFF }, { "rad", RadiationColor }, { "oth", OtherColor }
            };

        private static readonly Dictionary<int, PoiKind> Table = new Dictionary<int, PoiKind>();
        private static readonly Dictionary<int, PoiKind> Kinds = new Dictionary<int, PoiKind>();
        private static readonly PoiKind Unknown = new PoiKind
        {
            CategoryId = 0, Family = "oth", Icon = FallbackIcon, Tier = 2
        };
        private static readonly IEnumerable<string> Names;

        private static readonly Dictionary<uint, SolidColorBrush> BrushesByColor =
            new Dictionary<uint, SolidColorBrush>();
        private static readonly Dictionary<Tuple<uint, double, bool>, Pen> Pens =
            new Dictionary<Tuple<uint, double, bool>, Pen>();
        private static readonly Dictionary<Tuple<PoiStyleKind, uint, string, int>, DrawingGroup> Markers =
            new Dictionary<Tuple<PoiStyleKind, uint, string, int>, DrawingGroup>();
        private static readonly Dictionary<Tuple<PoiStyleKind, uint, string>, DrawingGroup> Clusters =
            new Dictionary<Tuple<PoiStyleKind, uint, string>, DrawingGroup>();

        private static readonly Dictionary<Tuple<PoiStyleKind, uint, string>, DrawingGroup> CountBadges =
            new Dictionary<Tuple<PoiStyleKind, uint, string>, DrawingGroup>();
        private static readonly Dictionary<Tuple<PoiStyleKind, uint, string, int, string>, DrawingGroup> TypeGroups =
            new Dictionary<Tuple<PoiStyleKind, uint, string, int, string>, DrawingGroup>();
        private static readonly Dictionary<Color, DrawingGroup> Dots = new Dictionary<Color, DrawingGroup>();

        static WpfPoiStyles()
        {
            Add("mil", "shield", 1, 1);
            Add("mil", "shield-off", 1, 456);
            Add("mil", "castle", 2, 14);
            Add("mil", "lock", 1, 763);
            Add("mil", "flask-conical", 1, 874);
            Add("mil", "crosshair", 2, 9);
            Add("mil", "door-closed", 2, 774);
            Add("mil", "warehouse", 2, 761);
            Add("mil", "package", 2, 320);
            Add("mil", "target", 2, 775);

            Add("out", "flag", 1, 80);
            Add("out", "swords", 2, 79);
            Add("out", "shopping-bag", 2, 82);
            Add("out", "cog", 2, 83);
            Add("out", "beer", 2, 143);
            Add("out", "scissors", 2, 870);

            Add("med", "hospital", 1, 151);
            Add("med", "pill", 2, 33);
            Add("med", "briefcase-medical", 2, 61);

            Add("poi", "star", 1, 26);
            Add("poi", "house", 1, 27);
            Add("poi", "building-2", 2, 31, 16, 420);

            Add("veh", "plane", 2, 78);
            Add("veh", "anchor", 3, 19);
            Add("veh", "waves", 3, 21);
            Add("veh", "ship", 3, 22);
            Add("veh", "bike", 3, 36);
            Add("veh", "car", 3, 20);
            Add("veh", "shopping-cart", 3, 23);
            Add("veh", "car-front", 2, 7);
            Add("veh", "wrench", 2, 2);
            Add("veh", "fuel", 2, 8);

            Add("bld", "wine", 2, 55);
            Add("bld", "beer", 2, 57);
            Add("bld", "music", 2, 56);
            Add("bld", "utensils", 2, 762);
            Add("bld", "shopping-basket", 2, 32);
            Add("bld", "church", 2, 5);
            Add("bld", "shield-user", 2, 10);
            Add("bld", "graduation-cap", 2, 62);
            Add("bld", "warehouse", 2, 12);
            Add("bld", "hammer", 2, 13);
            Add("bld", "trees", 2, 25);
            Add("bld", "box", 2, 34);
            Add("bld", "cylinder", 2, 864);
            Add("bld", "pickaxe", 2, 868);
            Add("bld", "lighthouse", 2, 18);

            Add("wat", "droplet", 2, 862, 861);
            Add("wat", "droplets", 2, 860, 867);
            Add("wat", "glass-water", 2, 863);
            Add("wat", "droplets", 3, 866);

            Add("crop", "apple", 3, 37, 49);
            Add("crop", "cherry", 3, 41, 52);
            Add("crop", "grape", 3, 45);
            Add("crop", "wheat", 3, 42);
            Add("crop", "carrot", 3, 40, 48);
            Add("crop", "bean", 3, 50);
            Add("crop", "leafy-green", 3, 39);
            Add("crop", "salad", 3, 38);
            Add("crop", "sprout", 3, 43, 47);
            Add("crop", "tree-palm", 3, 44);
            Add("crop", "flower", 3, 53);
            Add("crop", "citrus", 3, 54);
            Add("crop", "tree-deciduous", 3, 871, 872);
            Add("crop", "flower-2", 3, 873);

            Add("mat", "brick-wall", 3, 28);
            Add("mat", "package", 3, 29);
            Add("mat", "layers", 3, 30, 790);
            Add("mat", "tree-pine", 3, 60);
            Add("mat", "drill", 2, 6);
            Add("mat", "toolbox", 2, 778);
            Add("mat", "archive", 2, 59);
            Add("mat", "flame", 2, 421);
            Add("mat", "book", 2, 789);

            Add("qst", "phone", 2, 777);
            Add("qst", "clipboard-list", 2, 712);
            Add("qst", "book-open", 2, 865);
            Add("qst", "mailbox", 2, 803);

            Add("rad", "radiation", 2, 250, 252);
            Add("rad", "biohazard", 2, 251);
            Add("rad", "atom", 2, 642);

            Add("oth", "mountain", 2, 4, 859);
            Add("oth", "fish", 2, 858, 81);
            Add("oth", "tent", 2, 17);
            Add("oth", "target", 2, 776);
            Add("oth", "tower-control", 3, 24);
            Add("oth", "wheat", 3, 869);
            Add("oth", "waves", 2, 279);
            Add("oth", "anchor", 2, 58, 64);
            Add("oth", "anchor", 3, 63);
            Add("oth", "banknote", 2, 210);
            Add("oth", "fish", 3, 643);

            SortedSet<string> names = new SortedSet<string>(StringComparer.Ordinal);
            names.Add(FallbackIcon);
            foreach (PoiKind kind in Table.Values)
                names.Add(kind.Icon);
            Names = new List<string>(names).AsReadOnly();
        }

        private static void Add(string family, string icon, int tier, params int[] ids)
        {
            foreach (int id in ids)
            {
                Table.Add(id, new PoiKind
                {
                    CategoryId = id, Family = family, Icon = icon, Tier = tier
                });
            }
        }

        internal static IEnumerable<string> IconNames
        {
            get { return Names; }
        }

        internal static PoiStyleKind Parse(string id)
        {
            if (id != null)
            {
                id = id.Trim();
                for (int i = 0; i < Ids.Length; i++)
                {
                    if (string.Equals(Ids[i], id, StringComparison.OrdinalIgnoreCase))
                        return (PoiStyleKind)i;
                }
            }
            return Default;
        }

        internal static string Id(PoiStyleKind style)
        {
            int index = (int)style;
            return Ids[index >= 0 && index < Ids.Length ? index : (int)Default];
        }

        private static string SectionFamily(string section)
        {
            switch ((section ?? string.Empty).Trim().ToUpperInvariant())
            {
                case "BUNKERS": return "mil";
                case "OUTPOSTS": return "out";
                case "POINTS OF INTEREST": return "poi";
                case "VEHICLES": return "veh";
                case "BUILDINGS": return "bld";
                case "WATER SOURCES": return "wat";
                case "CROPS": return "crop";
                case "CONSTRUCTION MATERIALS":
                case "LOOT CONTAINERS": return "mat";
                case "QUESTS": return "qst";
                case "RADIATION": return "rad";
                default: return "oth";
            }
        }

        private static string ResolveIcon(string icon)
        {
            return !string.IsNullOrEmpty(icon) && WpfIcons.Has(icon) ? icon : FallbackIcon;
        }

        internal static PoiKind Kind(ScumMapCategory category)
        {
            if (category == null)
                return Unknown;

            lock (Gate)
            {
                PoiKind kind;
                if (Kinds.TryGetValue(category.Id, out kind))
                    return kind;

                if (Table.TryGetValue(category.Id, out kind))
                {
                    string icon = ResolveIcon(kind.Icon);
                    if (icon != kind.Icon)
                    {
                        kind = new PoiKind
                        {
                            CategoryId = category.Id, Family = kind.Family, Icon = icon, Tier = kind.Tier
                        };
                    }
                }
                else
                {
                    kind = new PoiKind
                    {
                        CategoryId = category.Id, Family = SectionFamily(category.Section),
                        Icon = FallbackIcon, Tier = 2
                    };
                }
                return Store(Kinds, category.Id, kind);
            }
        }

        internal static string DominantFamily(IList<ScumMapMarker> members,
            IDictionary<int, ScumMapCategory> categories)
        {
            if (members == null || members.Count == 0)
                return "oth";

            Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.Ordinal);
            List<string> order = new List<string>();
            foreach (ScumMapMarker marker in members)
            {
                if (marker == null)
                    continue;

                ScumMapCategory category = null;
                if (categories != null)
                    categories.TryGetValue(marker.CategoryId, out category);
                string family = Kind(category).Family;
                int count;
                if (!counts.TryGetValue(family, out count))
                    order.Add(family);
                counts[family] = count + 1;
            }

            string winner = "oth";
            int highest = 0;
            foreach (string family in order)
            {
                int count = counts[family];
                if (count > highest)
                {
                    highest = count;
                    winner = family;
                }
            }
            return winner;
        }

        // Each family has a unique ARGB value, so it also identifies the family in stamp keys.
        private static uint FamilyArgb(string family)
        {
            uint color;
            return family != null && Palette.TryGetValue(family, out color) ? color : OtherColor;
        }

        private static Color ToColor(uint argb)
        {
            return Color.FromArgb((byte)(argb >> 24), (byte)((argb >> 16) & 255),
                (byte)((argb >> 8) & 255), (byte)(argb & 255));
        }

        internal static Color FamilyColor(string family)
        {
            lock (Gate)
                return ToColor(FamilyArgb(family));
        }

        internal static Brush FamilyBrush(string family)
        {
            lock (Gate)
                return Solid(FamilyArgb(family));
        }

        private static bool UsesDarkInk(uint color)
        {
            return color == PoiColor || color == RadiationColor || color == OutpostColor;
        }

        internal static bool DarkInk(string family)
        {
            lock (Gate)
                return UsesDarkInk(FamilyArgb(family));
        }

        // Cache helpers run under Gate. A stamp is published only after its context closes
        // and Freeze has frozen the complete drawing tree.
        private static TValue Store<TKey, TValue>(Dictionary<TKey, TValue> cache, TKey key, TValue value)
        {
            if (cache.Count >= CacheLimit)
                cache.Clear();
            cache.Add(key, value);
            return value;
        }

        private static SolidColorBrush Solid(uint color)
        {
            SolidColorBrush brush;
            if (BrushesByColor.TryGetValue(color, out brush))
                return brush;
            brush = new SolidColorBrush(ToColor(color));
            brush.Freeze();
            return Store(BrushesByColor, color, brush);
        }

        private static Pen Stroke(uint color, double width, bool round = false)
        {
            var key = Tuple.Create(color, width, round);
            Pen pen;
            if (Pens.TryGetValue(key, out pen))
                return pen;
            pen = new Pen(Solid(color), width);
            if (round)
            {
                pen.StartLineCap = PenLineCap.Round;
                pen.EndLineCap = PenLineCap.Round;
                pen.LineJoin = PenLineJoin.Round;
            }
            pen.Freeze();
            return Store(Pens, key, pen);
        }

        private static int ValidTier(int tier)
        {
            return tier >= 1 && tier <= 3 ? tier : 2;
        }

        private static double ClusterRadius(int count)
        {
            return 10 + Math.Min(4, Math.Log10(count) * 3);
        }

        internal static double HitRadius(PoiStyleKind style, int tier, int count)
        {
            tier = ValidTier(tier);
            switch (style)
            {
                case PoiStyleKind.Badge:
                case PoiStyleKind.Pin:
                    if (count > 1) return ClusterRadius(count);
                    return tier == 1 ? 15 : tier == 2 ? 11 : 5;
                case PoiStyleKind.Tactical:
                    if (count > 1) return 12;
                    return tier == 1 ? 14 : tier == 2 ? 11 : 5;
                case PoiStyleKind.Minimal:
                    if (count > 1) return 6;
                    return tier == 1 ? 12 : tier == 2 ? 9 : 4;
                default:
                    return 9;
            }
        }

        internal static DrawingGroup Marker(PoiStyleKind style, string family, string icon, int tier)
        {
            if (style == PoiStyleKind.Classic)
                return null;

            lock (Gate)
            {
                uint color = FamilyArgb(family);
                tier = ValidTier(tier);
                icon = ResolveIcon(icon);
                var key = Tuple.Create(style, color, icon, tier);
                DrawingGroup stamp;
                if (Markers.TryGetValue(key, out stamp))
                    return stamp;

                stamp = new DrawingGroup();
                using (DrawingContext dc = stamp.Open())
                {
                    double r = HitRadius(style, tier, 1);
                    uint ink = UsesDarkInk(color) ? 0xFF121816 : White;
                    switch (style)
                    {
                        case PoiStyleKind.Badge:
                            if (tier == 1)
                                dc.DrawEllipse(Solid(0x59000000), null, new Point(0, 1.5), r + 1, r + 1);
                            Circle(dc, r, color, tier == 1 ? Stroke(White, 2) : Stroke(BadgeEdge, 1.5));
                            if (tier != 3)
                                DrawIcon(dc, icon, 0, r * 1.15, ink, 2.2);
                            break;

                        case PoiStyleKind.Tactical:
                            if (tier == 3)
                            {
                                Diamond(dc, 7, color, Stroke(DarkEdge, 1.3));
                                break;
                            }
                            double cut = tier == 1 ? 4 : 3;
                            dc.DrawGeometry(Solid(TacticalFill),
                                tier == 1 ? Stroke(color, 1.6) : Stroke(0xFF3A4540, 1),
                                Chamfer(r, r, cut));
                            dc.DrawRectangle(Solid(color), null, new Rect(-r, r - 2.5, 2 * r - cut, 2.5));
                            DrawIcon(dc, icon, -1, r * 1.25, color, 2.1);
                            break;

                        case PoiStyleKind.Pin:
                            if (tier == 3)
                            {
                                Circle(dc, r, color, Stroke(White, 1.5));
                                break;
                            }
                            double cy = -r * 2.35 + r;
                            dc.DrawEllipse(Solid(0x73000000), null, Origin, r * 0.45, r * 0.18);
                            dc.DrawGeometry(Solid(color), Stroke(White, tier == 1 ? 1.8 : 1.3),
                                PinGeometry(r, cy));
                            DrawIcon(dc, icon, cy, r * 1.15, ink, 2.3);
                            break;

                        case PoiStyleKind.Minimal:
                            if (tier == 3)
                            {
                                Circle(dc, 3.2, color, Stroke(DarkEdge, 1.4));
                                break;
                            }
                            if (tier == 1)
                                Diamond(dc, 24, 0x8C0B100E, Stroke(color, 1.6));
                            DrawIcon(dc, icon, 0, 17, color, 2.3, true);
                            break;

                        default:
                            return null;
                    }
                }
                stamp.Freeze();
                return Store(Markers, key, stamp);
            }
        }

        internal static DrawingGroup Cluster(PoiStyleKind style, string family, int count)
        {
            if (style == PoiStyleKind.Classic || count <= 1)
                return null;

            lock (Gate)
            {
                uint color = FamilyArgb(family);
                string label = count > 99 ? "99+" : count.ToString(CultureInfo.InvariantCulture);
                var key = Tuple.Create(style, color, label);
                DrawingGroup stamp;
                if (Clusters.TryGetValue(key, out stamp))
                    return stamp;

                stamp = new DrawingGroup();
                using (DrawingContext dc = stamp.Open())
                {
                    switch (style)
                    {
                        case PoiStyleKind.Badge:
                            double radius = ClusterRadius(count);
                            Circle(dc, radius + 3, (color & 0x00FFFFFFu) | 0x47000000u, null);
                            Circle(dc, radius, color, Stroke(BadgeEdge, 1.5));
                            CenteredCount(dc, label, UsesDarkInk(color) ? 0xFF111111 : White);
                            break;

                        case PoiStyleKind.Tactical:
                            dc.DrawGeometry(Solid(TacticalFill), Stroke(color, 1.5),
                                Chamfer(count < 10 ? 11 : 14, 11, 4));
                            CenteredCount(dc, label, color);
                            break;

                        case PoiStyleKind.Pin:
                            Circle(dc, ClusterRadius(count), White, Stroke(color, 3));
                            CenteredCount(dc, label, 0xFF18201C);
                            break;

                        case PoiStyleKind.Minimal:
                            Circle(dc, 3.5, color, Stroke(DarkEdge, 1.5));
                            FormattedText text = CountText(label, 10, color);
                            Geometry letters = text.BuildGeometry(new Point(6, -7 - text.Height / 2));
                            letters.Freeze();
                            dc.DrawGeometry(null, Stroke(DarkEdge, 2.6, true), letters);
                            dc.DrawGeometry(Solid(color), null, letters);
                            break;

                        default:
                            return null;
                    }
                }
                stamp.Freeze();
                return Store(Clusters, key, stamp);
            }
        }

        private static string BadgeLabel(int count)
        {
            return count > 99 ? "99+" : "\u00D7" + count.ToString(CultureInfo.InvariantCulture);
        }

        internal static DrawingGroup CountBadge(PoiStyleKind style, string family, int count)
        {
            lock (Gate)
                return GetCountBadge(style, FamilyArgb(family), BadgeLabel(count));
        }

        private static DrawingGroup GetCountBadge(PoiStyleKind style, uint color, string label)
        {
            var key = Tuple.Create(style, color, label);
            DrawingGroup stamp;
            if (CountBadges.TryGetValue(key, out stamp))
                return stamp;

            uint ink = White;
            uint plate = BadgeEdge;
            uint edge = White;
            double edgeWidth = 1.2;
            double corner = 6.5;
            switch (style)
            {
                case PoiStyleKind.Classic:
                    plate = 0xFF1B221D;
                    edge = 0xFFF0B232;
                    break;
                case PoiStyleKind.Badge:
                    break;
                case PoiStyleKind.Tactical:
                    plate = TacticalFill;
                    edge = ink = color;
                    corner = 1.5;
                    break;
                case PoiStyleKind.Pin:
                    plate = White;
                    edge = color;
                    edgeWidth = 1.4;
                    ink = 0xFF18201C;
                    break;
                case PoiStyleKind.Minimal:
                    ink = color;
                    break;
                default:
                    return null;
            }

            FormattedText text = CountText(label, 9, ink);
            Point topLeft = new Point(-text.Width / 2, -text.Height / 2);
            stamp = new DrawingGroup();
            using (DrawingContext dc = stamp.Open())
            {
                if (style == PoiStyleKind.Minimal)
                {
                    Geometry letters = text.BuildGeometry(topLeft);
                    letters.Freeze();
                    dc.DrawGeometry(null, Stroke(DarkEdge, 2.4, true), letters);
                    dc.DrawGeometry(Solid(ink), null, letters);
                }
                else
                {
                    double width = Math.Max(14, text.Width + 7);
                    dc.DrawRoundedRectangle(Solid(plate), Stroke(edge, edgeWidth),
                        new Rect(-width / 2, -6.5, width, 13), corner, corner);
                    dc.DrawText(text, topLeft);
                }
            }
            stamp.Freeze();
            return Store(CountBadges, key, stamp);
        }

        internal static Vector BadgeOffset(PoiStyleKind style, int tier)
        {
            tier = ValidTier(tier);
            double radius = HitRadius(style, tier, 1);
            switch (style)
            {
                case PoiStyleKind.Badge:
                    return new Vector(radius * 0.8, -radius * 0.8);
                case PoiStyleKind.Tactical:
                    return new Vector(radius, -radius);
                case PoiStyleKind.Pin:
                    if (tier == 3) return new Vector(5, -5);
                    double headY = -radius * 2.35 + radius;
                    return new Vector(radius * 0.8, headY - radius * 0.8);
                case PoiStyleKind.Minimal:
                    return tier == 3 ? new Vector(5, -5) : new Vector(radius, -radius);
                default:
                    return new Vector(7, -7);
            }
        }

        internal static DrawingGroup TypeGroup(PoiStyleKind style, string family, string icon, int tier, int count)
        {
            if (style == PoiStyleKind.Classic)
                return null;

            lock (Gate)
            {
                uint color = FamilyArgb(family);
                tier = ValidTier(tier);
                icon = ResolveIcon(icon);
                string label = BadgeLabel(count);
                var key = Tuple.Create(style, color, icon, tier, label);
                DrawingGroup stamp;
                if (TypeGroups.TryGetValue(key, out stamp))
                    return stamp;

                DrawingGroup marker = Marker(style, family, icon, tier);
                if (marker == null)
                    return null;

                Vector offset = BadgeOffset(style, tier);
                TranslateTransform translation = new TranslateTransform(offset.X, offset.Y);
                translation.Freeze();
                stamp = new DrawingGroup();
                using (DrawingContext dc = stamp.Open())
                {
                    dc.DrawDrawing(marker);
                    dc.PushTransform(translation);
                    dc.DrawDrawing(GetCountBadge(style, color, label));
                    dc.Pop();
                }
                stamp.Freeze();
                return Store(TypeGroups, key, stamp);
            }
        }

        internal static DrawingGroup Dot(Color color)
        {
            lock (Gate)
            {
                DrawingGroup stamp;
                if (Dots.TryGetValue(color, out stamp))
                    return stamp;

                SolidColorBrush fill = new SolidColorBrush(color);
                fill.Freeze();
                stamp = new DrawingGroup();
                using (DrawingContext dc = stamp.Open())
                    dc.DrawEllipse(fill, Stroke(DarkEdge, 1.2), Origin, 3.2, 3.2);
                stamp.Freeze();
                return Store(Dots, color, stamp);
            }
        }

        private static FormattedText CountText(string label, double size, uint color)
        {
            return new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                CountFace, size, Solid(color), 1.0);
        }

        private static void CenteredCount(DrawingContext dc, string label, uint color)
        {
            FormattedText text = CountText(label, 11, color);
            dc.DrawText(text, new Point(-text.Width / 2, -text.Height / 2));
        }

        private static void Circle(DrawingContext dc, double radius, uint fill, Pen outline)
        {
            dc.DrawEllipse(Solid(fill), outline, Origin, radius, radius);
        }

        private static void Diamond(DrawingContext dc, double side, uint fill, Pen outline)
        {
            RotateTransform rotation = new RotateTransform(45);
            rotation.Freeze();
            dc.PushTransform(rotation);
            dc.DrawRectangle(Solid(fill), outline, new Rect(-side / 2, -side / 2, side, side));
            dc.Pop();
        }

        private static void DrawIcon(DrawingContext dc, string icon, double cy, double size,
            uint color, double width, bool halo = false)
        {
            Geometry geometry = WpfIcons.Geometry(icon, size);
            TranslateTransform offset = new TranslateTransform(-size / 2, cy - size / 2);
            offset.Freeze();
            dc.PushTransform(offset);
            if (halo)
                dc.DrawGeometry(null, Stroke(DarkEdge, 5.5 * size / 24, true), geometry);
            dc.DrawGeometry(null, Stroke(color, width * size / 24, true), geometry);
            dc.Pop();
        }

        private static StreamGeometry Chamfer(double halfWidth, double halfHeight, double cut)
        {
            StreamGeometry geometry = new StreamGeometry();
            using (StreamGeometryContext path = geometry.Open())
            {
                path.BeginFigure(new Point(-halfWidth + cut, -halfHeight), true, true);
                path.LineTo(new Point(halfWidth, -halfHeight), true, false);
                path.LineTo(new Point(halfWidth, halfHeight - cut), true, false);
                path.LineTo(new Point(halfWidth - cut, halfHeight), true, false);
                path.LineTo(new Point(-halfWidth, halfHeight), true, false);
                path.LineTo(new Point(-halfWidth, -halfHeight + cut), true, false);
            }
            geometry.Freeze();
            return geometry;
        }

        private static StreamGeometry PinGeometry(double r, double cy)
        {
            StreamGeometry geometry = new StreamGeometry();
            using (StreamGeometryContext path = geometry.Open())
            {
                path.BeginFigure(Origin, true, true);
                path.BezierTo(new Point(-r * 0.35, -r * 0.55), new Point(-r, cy + r * 0.62),
                    new Point(-r, cy), true, false);
                path.ArcTo(new Point(r, cy), new Size(r, r), 0, true,
                    SweepDirection.Clockwise, true, false);
                path.BezierTo(new Point(r, cy + r * 0.62), new Point(r * 0.35, -r * 0.55),
                    Origin, true, false);
            }
            geometry.Freeze();
            return geometry;
        }
    }
}
