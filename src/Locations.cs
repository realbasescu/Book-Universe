using System;
using System.Collections.Generic;
using System.Linq;

namespace BookDownloader
{
    /// <summary>Regiunile istorice ale României (și Republica Moldova), cu orașele lor, pentru filtrul pe locație.</summary>
    public static class Locations
    {
        public const string Online = "Online (livrare în toată țara)";
        public const string Other = "Alte localități";

        public static readonly KeyValuePair<string, string[]>[] Regions =
        {
            R("București și Ilfov", "București", "Voluntari", "Otopeni", "Buftea"),
            R("Muntenia", "Ploiești", "Pitești", "Târgoviște", "Buzău", "Brăila", "Giurgiu", "Călărași", "Slobozia", "Alexandria", "Câmpina", "Sinaia"),
            R("Oltenia", "Craiova", "Râmnicu Vâlcea", "Târgu Jiu", "Drobeta-Turnu Severin", "Slatina", "Caracal"),
            R("Dobrogea", "Constanța", "Tulcea", "Mangalia", "Medgidia"),
            R("Moldova", "Iași", "Bacău", "Galați", "Botoșani", "Piatra Neamț", "Vaslui", "Bârlad", "Focșani", "Roman", "Onești"),
            R("Bucovina", "Suceava", "Rădăuți", "Câmpulung Moldovenesc", "Fălticeni"),
            R("Transilvania", "Cluj-Napoca", "Brașov", "Sibiu", "Târgu Mureș", "Alba Iulia", "Bistrița", "Deva", "Hunedoara", "Sfântu Gheorghe", "Miercurea Ciuc", "Mediaș", "Sighișoara", "Zalău", "Turda", "Făgăraș"),
            R("Banat", "Timișoara", "Reșița", "Lugoj", "Caransebeș"),
            R("Crișana", "Oradea", "Arad", "Satu Mare"),
            R("Maramureș", "Baia Mare", "Sighetu Marmației"),
            R("Republica Moldova", "Chișinău", "Bălți", "Cahul", "Orhei"),
        };

        static KeyValuePair<string, string[]> R(string region, params string[] cities) { return new KeyValuePair<string, string[]>(region, cities); }

        /// <summary>Regiunea unui oraș (după numele scris cu sau fără diacritice).</summary>
        public static string RegionOf(string city)
        {
            string f = StoreSearch.Fold(city ?? "").Trim();
            foreach (var r in Regions)
                if (r.Value.Any(c => StoreSearch.Fold(c) == f)) return r.Key;
            return Other;
        }

        /// <summary>Numele orașului scris corect (cu diacritice), dacă e cunoscut.</summary>
        public static string Canonical(string city)
        {
            string f = StoreSearch.Fold(city ?? "").Trim();
            foreach (var r in Regions)
                foreach (var c in r.Value) if (StoreSearch.Fold(c) == f) return c;
            return (city ?? "").Trim();
        }

        public static IEnumerable<string> AllCities { get { return Regions.SelectMany(r => r.Value); } }

        /// <summary>Textul scurt al filtrului: „Toate orașele”, „Iași, Cluj-Napoca”, „Moldova” …</summary>
        public static string Describe(ICollection<string> cities, bool includeOnline)
        {
            if (cities == null || cities.Count == 0) return "Toate orașele";
            var set = new HashSet<string>(cities.Select(StoreSearch.Fold));
            var whole = Regions.Where(r => r.Value.All(c => set.Contains(StoreSearch.Fold(c)))).Select(r => r.Key).ToList();
            var rest = cities.Where(c => !whole.Contains(RegionOf(c))).ToList();
            var parts = whole.Concat(rest).ToList();
            string t = parts.Count <= 3 ? string.Join(", ", parts) : string.Join(", ", parts.Take(2)) + " și încă " + (parts.Count - 2);
            return t + (includeOnline ? " + online" : "");
        }
    }
}
