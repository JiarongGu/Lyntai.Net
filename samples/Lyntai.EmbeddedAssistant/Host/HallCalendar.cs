using System.Text.Json;

namespace Lyntai.EmbeddedAssistant;

/// <summary>One evening booked.</summary>
public sealed record Booking(int Id, DateOnly Day, string Title);

/// <summary>The application as it was before the assistant: a hall's bookings, in a file of its own. It knows nothing of Lyntai, its
/// rules are its own, and its screens go on calling it directly.</summary>
public sealed class HallCalendar(string file)
{
    private readonly Lock _lock = new();
    private readonly List<Booking> _bookings = File.Exists(file) ? JsonSerializer.Deserialize<List<Booking>>(File.ReadAllText(file))! : [];

    public IReadOnlyList<Booking> All
    {
        get { lock (_lock) return [.. _bookings.OrderBy(b => b.Day)]; }
    }

    public Booking Book(DateOnly day, string title)
    {
        lock (_lock)
        {
            if (_bookings.Find(b => b.Day == day) is { } taken) throw new InvalidOperationException($"{day:yyyy-MM-dd} is taken by \"{taken.Title}\".");
            var booking = new Booking(_bookings.Select(b => b.Id).DefaultIfEmpty().Max() + 1, day, title);
            _bookings.Add(booking);
            Save();
            return booking;
        }
    }

    public Booking Cancel(int id)
    {
        lock (_lock)
        {
            var booking = _bookings.Find(b => b.Id == id) ?? throw new InvalidOperationException($"There is no booking {id}.");
            _bookings.Remove(booking);
            Save();
            return booking;
        }
    }

    private void Save() => File.WriteAllText(file, JsonSerializer.Serialize(_bookings));
}
