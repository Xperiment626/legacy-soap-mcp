using System.Globalization;
using System.Net;
using System.Text;
using System.Xml.Linq;

// A stand-in for an old ASMX web service (SOAP 1.1, document/literal) so the MCP bridge
// can be developed and demoed without access to the real system. In-memory data only.
//
//   dotnet run --project src/GymSoft.MockApi            -> http://localhost:5080/GymService.asmx
//   GET  /GymService.asmx?wsdl                          -> the WSDL
//   POST /GymService.asmx  (SOAPAction header)          -> SOAP responses / faults

var port = int.TryParse(Environment.GetEnvironmentVariable("MOCK_PORT"), out var p) ? p : 5080;
var wsdl = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "GymService.wsdl"))
    .Replace("http://localhost:5080/", $"http://localhost:{port}/");
var store = new GymStore(DateOnly.FromDateTime(DateTime.UtcNow));

using var listener = new HttpListener();
listener.Prefixes.Add($"http://localhost:{port}/");
listener.Start();
Console.WriteLine($"GymSoft mock ASMX listening on http://localhost:{port}/GymService.asmx");

while (true)
{
    var ctx = await listener.GetContextAsync();
    _ = Task.Run(() => Handle(ctx));
}

void Handle(HttpListenerContext ctx)
{
    var req = ctx.Request;
    try
    {
        if (req.HttpMethod == "GET" && req.Url!.Query.Contains("wsdl", StringComparison.OrdinalIgnoreCase))
        {
            Write(ctx, 200, wsdl);
            return;
        }
        if (req.HttpMethod != "POST")
        {
            Write(ctx, 405, "", "text/plain");
            return;
        }

        using var reader = new StreamReader(req.InputStream, Encoding.UTF8);
        var doc = XDocument.Parse(reader.ReadToEnd());
        var call = doc.Root!.Element(Soap.Env + "Body")!.Elements().First();
        var (status, body) = Soap.Dispatch(store, call);
        Write(ctx, status, body.ToString(SaveOptions.DisableFormatting));
    }
    catch (Exception ex)
    {
        Write(ctx, 500, Soap.Fault("soap:Client", "Server was unable to read request. " + ex.Message).ToString());
    }
}

static void Write(HttpListenerContext ctx, int status, string body, string contentType = "text/xml; charset=utf-8")
{
    var bytes = Encoding.UTF8.GetBytes(body);
    ctx.Response.StatusCode = status;
    ctx.Response.ContentType = contentType;
    ctx.Response.ContentLength64 = bytes.Length;
    ctx.Response.OutputStream.Write(bytes);
    ctx.Response.Close();
}

static class Soap
{
    public static readonly XNamespace Env = "http://schemas.xmlsoap.org/soap/envelope/";
    public static readonly XNamespace Ns = "http://gymsoft.example/";

    public static (int, XDocument) Dispatch(GymStore s, XElement call)
    {
        string Str(string n) => call.Element(Ns + n)?.Value ?? throw new ArgumentException($"Missing {n}");
        int Int(string n) => int.Parse(Str(n), CultureInfo.InvariantCulture);
        bool? OptBool(string n) => call.Element(Ns + n) is { } e ? bool.Parse(e.Value) : null;

        try
        {
            var op = call.Name.LocalName;
            object? result = op switch
            {
                "SearchMembers" => s.Search(Str("query"), call.Element(Ns + "maxResults") is { } m ? int.Parse(m.Value) : 10)
                    .Select(MemberXml),
                "GetMember" => MemberXml(s.Member(Int("memberId"))).Elements(),
                "GetMembershipStatus" => StatusXml(s.Member(Int("memberId"))),
                "ListClasses" => s.Classes(DateOnly.ParseExact(Str("date"), "yyyy-MM-dd", CultureInfo.InvariantCulture)).Select(ClassXml),
                "BookClass" => BookingXml(s.Book(Int("memberId"), Int("classId"))),
                "CancelBooking" => s.Cancel(Int("bookingId")) ? "true" : "false",
                "GetInvoices" => s.Invoices(Int("memberId"), OptBool("onlyUnpaid") ?? false).Select(InvoiceXml),
                _ => throw new ArgumentException($"Unknown operation {op}"),
            };
            return (200, Envelope(new XElement(Ns + (op + "Response"), new XElement(Ns + (op + "Result"), result))));
        }
        catch (KeyNotFoundException ex) { return (500, Fault("soap:Server", ex.Message)); }
        catch (InvalidOperationException ex) { return (500, Fault("soap:Server", ex.Message)); }
        catch (Exception ex) when (ex is ArgumentException or FormatException) { return (500, Fault("soap:Client", ex.Message)); }
    }

    static XElement MemberXml(Member m) => new(Ns + "Member",
        new XElement(Ns + "Id", m.Id), new XElement(Ns + "FullName", m.FullName),
        new XElement(Ns + "Email", m.Email), new XElement(Ns + "HomeClub", m.HomeClub));

    static IEnumerable<XElement> StatusXml(Member m) =>
    [
        new XElement(Ns + "MemberId", m.Id), new XElement(Ns + "Plan", m.Plan),
        new XElement(Ns + "Status", m.ExpiresOn < DateOnly.FromDateTime(DateTime.UtcNow) ? "Expired" : "Active"),
        new XElement(Ns + "ExpiresOn", m.ExpiresOn.ToString("yyyy-MM-dd")),
    ];

    static XElement ClassXml(GymClass c) => new(Ns + "GymClass",
        new XElement(Ns + "Id", c.Id), new XElement(Ns + "Name", c.Name), new XElement(Ns + "Coach", c.Coach),
        new XElement(Ns + "StartsAt", c.StartsAt.ToString("yyyy-MM-ddTHH:mm:ss")), new XElement(Ns + "SpotsLeft", c.SpotsLeft));

    static IEnumerable<XElement> BookingXml(Booking b) =>
    [
        new XElement(Ns + "BookingId", b.Id), new XElement(Ns + "MemberId", b.MemberId),
        new XElement(Ns + "ClassId", b.ClassId), new XElement(Ns + "Status", b.Status),
    ];

    static XElement InvoiceXml(Invoice i) => new(Ns + "Invoice",
        new XElement(Ns + "Number", i.Number), new XElement(Ns + "Amount", i.Amount.ToString("0.00", CultureInfo.InvariantCulture)),
        new XElement(Ns + "DueOn", i.DueOn.ToString("yyyy-MM-dd")), new XElement(Ns + "Paid", i.Paid ? "true" : "false"));

    static XDocument Envelope(XElement payload) => new(
        new XElement(Env + "Envelope", new XAttribute(XNamespace.Xmlns + "soap", Env.NamespaceName),
            new XElement(Env + "Body", payload)));

    public static XDocument Fault(string code, string message) => Envelope(
        new XElement(Env + "Fault", new XElement("faultcode", code), new XElement("faultstring", message)));
}

record Member(int Id, string FullName, string Email, string HomeClub, string Plan, DateOnly ExpiresOn);
record GymClass(int Id, string Name, string Coach, DateTime StartsAt, int Capacity) { public int SpotsLeft { get; set; } = Capacity; }
record Booking(int Id, int MemberId, int ClassId) { public string Status { get; set; } = "Confirmed"; }
record Invoice(string Number, int MemberId, decimal Amount, DateOnly DueOn, bool Paid);

sealed class GymStore
{
    readonly object _gate = new();
    readonly List<Member> _members;
    readonly List<GymClass> _classes = [];
    readonly List<Booking> _bookings = [];
    readonly List<Invoice> _invoices;
    int _nextBooking = 5001;

    public GymStore(DateOnly today)
    {
        _members =
        [
            new(101, "Ana Torres", "ana.torres@example.com", "Quito Norte", "Monthly", today.AddDays(20)),
            new(102, "Bruno Díaz", "bruno.diaz@example.com", "Cumbayá", "Annual", today.AddDays(-3)),
            new(103, "Carla Mena", "carla.mena@example.com", "Quito Norte", "Class pack", today.AddDays(45)),
            new(104, "Ana Lucía Ruiz", "alruiz@example.com", "Cumbayá", "Monthly", today.AddDays(2)),
        ];
        var id = 900;
        for (var d = 0; d < 7; d++)
        {
            var day = today.AddDays(d).ToDateTime(TimeOnly.MinValue);
            _classes.Add(new(++id, "Spinning", "Diego", day.AddHours(7), 20));
            _classes.Add(new(++id, "Yoga", "Maite", day.AddHours(18), 15));
            _classes.Add(new(++id, "CrossFit", "Pablo", day.AddHours(19), 1));
        }
        _invoices =
        [
            new("INV-2026-0451", 101, 39.90m, today.AddDays(-25), true),
            new("INV-2026-0518", 101, 39.90m, today.AddDays(5), false),
            new("INV-2026-0409", 102, 420.00m, today.AddDays(-40), false),
        ];
    }

    public IEnumerable<Member> Search(string q, int max) =>
        _members.Where(m => m.FullName.Contains(q, StringComparison.OrdinalIgnoreCase)
                            || m.Email.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(Math.Clamp(max, 1, 50));

    public Member Member(int id) => _members.FirstOrDefault(m => m.Id == id)
        ?? throw new KeyNotFoundException($"Member {id} not found.");

    public IEnumerable<GymClass> Classes(DateOnly date) =>
        _classes.Where(c => DateOnly.FromDateTime(c.StartsAt) == date);

    public Booking Book(int memberId, int classId)
    {
        lock (_gate)
        {
            var member = Member(memberId);
            if (member.ExpiresOn < DateOnly.FromDateTime(DateTime.UtcNow))
                throw new InvalidOperationException($"Membership for member {memberId} is expired.");
            var cls = _classes.FirstOrDefault(c => c.Id == classId) ?? throw new KeyNotFoundException($"Class {classId} not found.");
            if (_bookings.Any(b => b.MemberId == memberId && b.ClassId == classId && b.Status == "Confirmed"))
                throw new InvalidOperationException("Member already booked this class.");
            if (cls.SpotsLeft <= 0) throw new InvalidOperationException("Class is full.");
            cls.SpotsLeft--;
            var booking = new Booking(_nextBooking++, memberId, classId);
            _bookings.Add(booking);
            return booking;
        }
    }

    public bool Cancel(int bookingId)
    {
        lock (_gate)
        {
            var b = _bookings.FirstOrDefault(x => x.Id == bookingId && x.Status == "Confirmed");
            if (b is null) return false;
            b.Status = "Cancelled";
            _classes.First(c => c.Id == b.ClassId).SpotsLeft++;
            return true;
        }
    }

    public IEnumerable<Invoice> Invoices(int memberId, bool onlyUnpaid)
    {
        Member(memberId);
        return _invoices.Where(i => i.MemberId == memberId && (!onlyUnpaid || !i.Paid));
    }
}
