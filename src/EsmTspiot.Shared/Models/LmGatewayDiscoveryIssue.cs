namespace EsmTspiot.Shared.Models
{
    // Display only. Never feed an old identity into a registration or binding plan.
    public sealed class KktDisplayInfo
    {
        public string Inn { get; set; }
        public string Fn { get; set; }
        public string SoftwarePort { get; set; }
        public System.DateTime? ConfirmedAt { get; set; }
        public string Source
        {
            get { return ConfirmedAt.HasValue ? "ЕСМ · " + ConfirmedAt.Value.ToString("dd.MM HH:mm:ss") : "Сохранённое назначение ЛМ"; }
        }
    }

    public sealed class LmGatewayDiscoveryIssue
    {
        public string InstanceId { get; set; }
        public KktInstanceInfo Instance { get; set; }
        public bool CanCompleteRegistration { get; set; }
        public bool DkktUnavailable { get; set; }
        public KktDisplayInfo LastKnown { get; set; }
        public string SavedEndpoint { get; set; }
        public string Message { get; set; }
    }
}
