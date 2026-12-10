using System.Collections.Generic;

namespace EsmTspiot.Shared.Models
{
    public sealed class LmGatewayDiscovery
    {
        public LmGatewayDiscovery()
        {
            Instances = new List<KktInstanceInfo>();
            Items = new List<LmGatewayKkt>();
            Issues = new List<LmGatewayDiscoveryIssue>();
        }

        public IList<KktInstanceInfo> Instances { get; internal set; }
        public IList<LmGatewayKkt> Items { get; private set; }
        public IList<LmGatewayDiscoveryIssue> Issues { get; private set; }
        public bool HasReadFailures { get; internal set; }
        public bool EsmReachable { get; internal set; }
        public string ErrorMessage { get; set; }

        public bool IsSuccessful
        {
            get { return string.IsNullOrWhiteSpace(ErrorMessage); }
        }
    }
}
