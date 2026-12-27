namespace Slottergeist.Domain;

public class IntegrationSettings
{
    public Guid CompanyId { get; set; }
    public bool Enabled { get; set; }
    public Guid? RecoveryEventId { get; set; }
    public int Revision { get; set; }
    public bool Paused { get; set; }
    public string Url { get; set; } = "";
    public string KeyHash { get; set; } = "";
    public string ProtectedSecret { get; set; } = "";
}
public class OutboxMessage
{
    public Guid Id { get; set; }
    public Guid CompanyId { get; set; }
    public Guid? BookingId { get; set; }
    public int? BookingVersion { get; set; }
    public bool Superseded { get; set; }
    public string Payload { get; set; } = "";
    public string Type { get; set; } = "";
    public int Attempts { get; set; }
    public DateTime Next { get; set; }
    public Guid? LeaseId { get; set; }
    public DateTime? LeaseUntil { get; set; }
    public DateTime? Sent { get; set; }
    public bool Failed { get; set; }
}
public class InboxMessage
{
    public Guid CompanyId { get; set; }
    public Guid EventId { get; set; }
    public string Fingerprint { get; set; } = "";
    public string Result { get; set; } = "";
}
public class IntegrationLog
{
    public long Id { get; set; }
    public Guid CompanyId { get; set; }
    public DateTime At { get; set; }
    public Guid EventId { get; set; }
    public string Text { get; set; } = "";
}
