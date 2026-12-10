using System.Globalization;

namespace PrismLight;

/// <summary>When a section is lit, and which effect it uses on which dates.</summary>
public sealed class Schedule
{
    public bool Enabled { get; set; }
    /// <summary>"sunset" or "time".</summary>
    public string OnMode { get; set; } = "sunset";
    public string OnTime { get; set; } = "17:00";
    public int OnOffsetMinutes { get; set; }          // e.g. -15 = 15 minutes before sunset
    /// <summary>"time" or "sunrise".</summary>
    public string OffMode { get; set; } = "time";
    public string OffTime { get; set; } = "00:00";
    public int OffOffsetMinutes { get; set; }
    /// <summary>Switch effect by date (first matching rule wins); outside every rule the section's own effect is used.</summary>
    public bool SeasonsEnabled { get; set; }   // off for new zones; turn on in Schedule…
    public List<SeasonRule> Seasons { get; set; } = SeasonRule.Defaults();
    /// <summary>Everyday rotation (used when no date rule matches). Empty = the section's own effect.</summary>
    public List<string> Rotation { get; set; } = new();
    /// <summary>Minutes each effect runs before the next one in a rotation.</summary>
    public int RotateMinutes { get; set; } = 15;
}

public sealed class SeasonRule
{
    public string From { get; set; } = "10-01";   // MM-dd
    public string To { get; set; } = "10-31";     // MM-dd (may wrap past New Year)
    public string Effect { get; set; } = "Halloween";
    /// <summary>Several effects to rotate through on these dates (when empty, just <see cref="Effect"/>).</summary>
    public List<string> Effects { get; set; } = new();
    /// <summary>The usable effects of this rule, in order.</summary>
    public List<string> Pool() => (Effects.Count > 0 ? Effects : new List<string> { Effect }).Where(Scheduler.Exists).ToList();

    public static List<SeasonRule> Defaults() => new()
    {
        new() { From = "12-31", To = "01-01", Effect = "New Year's" },
        new() { From = "11-25", To = "01-06", Effect = "Christmas" },
        new() { From = "10-01", To = "10-31", Effect = "Halloween" },
        new() { From = "02-07", To = "02-14", Effect = "Valentine's" },
        new() { From = "03-10", To = "03-17", Effect = "St. Patrick's" },
        new() { From = "06-28", To = "07-05", Effect = "Fourth of July" },
    };

    public bool Matches(DateTime d)
    {
        if (!TryMd(From, out int f) || !TryMd(To, out int t)) return false;
        int x = d.Month * 100 + d.Day;
        return f <= t ? x >= f && x <= t : x >= f || x <= t; // wraps over New Year
    }

    static bool TryMd(string s, out int md)
    {
        md = 0;
        var p = s.Split('-', '/');
        if (p.Length != 2 || !int.TryParse(p[0], out int m) || !int.TryParse(p[1], out int d) || m is < 1 or > 12 || d is < 1 or > 31) return false;
        md = m * 100 + d; return true;
    }
}

/// <summary>Evaluates schedules: is a section on right now, which effect, and a human-readable status.</summary>
public static class Scheduler
{
    public static bool Exists(string name) => EffectRegistry.All.Any(e => e.Name == name);

    public readonly record struct State(bool On, string? Effect, string Status);

    public static State Evaluate(Schedule sc, string baseEffect, double? lat, double? lon, DateTime now)
    {
        // which effects are in play: a matching date rule wins, then the everyday rotation, else the section's own effect
        List<string>? pool = null;
        if (sc.SeasonsEnabled) pool = sc.Seasons.Select(r => r.Matches(now) ? r.Pool() : null).FirstOrDefault(p => p is { Count: > 0 });
        if (pool == null) { var rot = sc.Rotation.Where(Exists).ToList(); if (rot.Count > 0) pool = rot; }
        string? effect = pool == null ? null : pool[(int)((now - now.Date).TotalMinutes / Math.Max(1, sc.RotateMinutes)) % pool.Count];
        string fx = (effect ?? baseEffect) + (pool is { Count: > 1 } ? $" (rotating {pool.Count})" : "");
        if (!sc.Enabled) return new State(true, effect, fx);

        bool needSun = sc.OnMode == "sunset" || sc.OffMode == "sunrise";
        if (needSun && (lat == null || lon == null))
            return new State(true, effect, $"{fx} · schedule needs a location");

        // windows that started yesterday or today (an evening window usually ends after midnight)
        foreach (var day in new[] { now.Date.AddDays(-1), now.Date })
        {
            var (on, off) = Window(sc, day, lat, lon);
            if (now >= on && now < off) return new State(true, effect, $"{fx} · on until {Clock(off)}");
        }
        var (nextOn, _) = Window(sc, now.Date, lat, lon);
        if (nextOn <= now) nextOn = Window(sc, now.Date.AddDays(1), lat, lon).on;
        return new State(false, effect, $"off · {fx} at {Clock(nextOn)}");
    }

    static (DateTime on, DateTime off) Window(Schedule sc, DateTime day, double? lat, double? lon)
    {
        DateTime on = sc.OnMode == "sunset" ? Sun(day, lat!.Value, lon!.Value, sunset: true) : At(day, sc.OnTime);
        on = on.AddMinutes(sc.OnOffsetMinutes);
        DateTime off = sc.OffMode == "sunrise" ? Sun(day.AddDays(1), lat!.Value, lon!.Value, sunset: false) : At(day, sc.OffTime);
        off = off.AddMinutes(sc.OffOffsetMinutes);
        while (off <= on) off = off.AddDays(1); // e.g. on 5 PM, off 12 AM → midnight that night
        return (on, off);
    }

    static DateTime At(DateTime day, string hhmm) =>
        TimeSpan.TryParse(hhmm, CultureInfo.InvariantCulture, out var t) ? day.Date + t : day.Date.AddHours(17);

    static string Clock(DateTime t) => t.ToString("h:mm tt", CultureInfo.CurrentCulture);

    /// <summary>Local sunrise/sunset (NOAA solar position algorithm, accurate to about a minute).</summary>
    public static DateTime Sun(DateTime day, double lat, double lon, bool sunset)
    {
        int n = day.DayOfYear;
        double g = 2 * Math.PI / 365 * (n - 1 + 0.5);
        double eqTime = 229.18 * (0.000075 + 0.001868 * Math.Cos(g) - 0.032077 * Math.Sin(g) - 0.014615 * Math.Cos(2 * g) - 0.040849 * Math.Sin(2 * g));
        double decl = 0.006918 - 0.399912 * Math.Cos(g) + 0.070257 * Math.Sin(g) - 0.006758 * Math.Cos(2 * g)
                      + 0.000907 * Math.Sin(2 * g) - 0.002697 * Math.Cos(3 * g) + 0.00148 * Math.Sin(3 * g);
        double la = lat * Math.PI / 180;
        double cosH = (Math.Cos(90.833 * Math.PI / 180) - Math.Sin(la) * Math.Sin(decl)) / (Math.Cos(la) * Math.Cos(decl));
        cosH = Math.Clamp(cosH, -1, 1); // polar day/night: clamp instead of failing
        double ha = Math.Acos(cosH) * 180 / Math.PI;
        double minutesUtc = 720 - 4 * (lon + (sunset ? -ha : ha)) - eqTime;
        var utc = DateTime.SpecifyKind(day.Date, DateTimeKind.Utc).AddMinutes(minutesUtc);
        return TimeZoneInfo.ConvertTimeFromUtc(utc, TimeZoneInfo.Local);
    }
}

/// <summary>Built-in city list so sunset times work without sending a location anywhere.</summary>
public static class Cities
{
    public static readonly (string Name, double Lat, double Lon)[] All =
    {
        ("Albuquerque, NM", 35.08, -106.65), ("Anchorage, AK", 61.22, -149.90), ("Atlanta, GA", 33.75, -84.39),
        ("Austin, TX", 30.27, -97.74), ("Baltimore, MD", 39.29, -76.61), ("Bend, OR", 44.06, -121.31),
        ("Boise, ID", 43.62, -116.20), ("Boston, MA", 42.36, -71.06), ("Charlotte, NC", 35.23, -80.84),
        ("Chicago, IL", 41.88, -87.63), ("Cincinnati, OH", 39.10, -84.51), ("Cleveland, OH", 41.50, -81.69),
        ("Columbus, OH", 39.96, -83.00), ("Dallas, TX", 32.78, -96.80), ("Denver, CO", 39.74, -104.99),
        ("Detroit, MI", 42.33, -83.05), ("El Paso, TX", 31.76, -106.49), ("Eugene, OR", 44.05, -123.09),
        ("Fresno, CA", 36.74, -119.79), ("Honolulu, HI", 21.31, -157.86), ("Houston, TX", 29.76, -95.37),
        ("Indianapolis, IN", 39.77, -86.16), ("Jacksonville, FL", 30.33, -81.66), ("Kansas City, MO", 39.10, -94.58),
        ("Las Vegas, NV", 36.17, -115.14), ("Los Angeles, CA", 34.05, -118.24), ("Louisville, KY", 38.25, -85.76),
        ("Memphis, TN", 35.15, -90.05), ("Miami, FL", 25.76, -80.19), ("Milwaukee, WI", 43.04, -87.91),
        ("Minneapolis, MN", 44.98, -93.27), ("Nashville, TN", 36.16, -86.78), ("New Orleans, LA", 29.95, -90.07),
        ("New York, NY", 40.71, -74.01), ("Oklahoma City, OK", 35.47, -97.52), ("Omaha, NE", 41.26, -95.93),
        ("Orlando, FL", 28.54, -81.38), ("Philadelphia, PA", 39.95, -75.17), ("Phoenix, AZ", 33.45, -112.07),
        ("Pittsburgh, PA", 40.44, -79.99), ("Portland, ME", 43.66, -70.26), ("Portland, OR", 45.52, -122.68),
        ("Raleigh, NC", 35.78, -78.64), ("Reno, NV", 39.53, -119.81), ("Sacramento, CA", 38.58, -121.49),
        ("Salt Lake City, UT", 40.76, -111.89), ("San Antonio, TX", 29.42, -98.49), ("San Diego, CA", 32.72, -117.16),
        ("San Francisco, CA", 37.77, -122.42), ("San Jose, CA", 37.34, -121.89), ("Santa Barbara, CA", 34.42, -119.70),
        ("Seattle, WA", 47.61, -122.33), ("Spokane, WA", 47.66, -117.43), ("St. Louis, MO", 38.63, -90.20),
        ("Tacoma, WA", 47.25, -122.44), ("Tampa, FL", 27.95, -82.46), ("Tucson, AZ", 32.22, -110.97),
        ("Vancouver, WA", 45.64, -122.66), ("Washington, DC", 38.91, -77.04),
        ("Calgary, Canada", 51.05, -114.07), ("Montreal, Canada", 45.50, -73.57), ("Toronto, Canada", 43.65, -79.38),
        ("Vancouver, Canada", 49.28, -123.12), ("Mexico City, Mexico", 19.43, -99.13),
        ("Amsterdam, Netherlands", 52.37, 4.90), ("Berlin, Germany", 52.52, 13.40), ("Dublin, Ireland", 53.35, -6.26),
        ("London, UK", 51.51, -0.13), ("Madrid, Spain", 40.42, -3.70), ("Paris, France", 48.86, 2.35),
        ("Rome, Italy", 41.90, 12.50), ("Stockholm, Sweden", 59.33, 18.07),
        ("Sydney, Australia", -33.87, 151.21), ("Melbourne, Australia", -37.81, 144.96), ("Auckland, New Zealand", -36.85, 174.76),
        ("Tokyo, Japan", 35.68, 139.69), ("Singapore", 1.35, 103.82),
    };
}
