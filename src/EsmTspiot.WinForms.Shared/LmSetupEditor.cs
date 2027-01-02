using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using EsmTspiot.Shared.Models;
using EsmTspiot.Shared.Services;

namespace EsmTspiot.WinForms.Shared
{
    internal sealed class LmSetupEditor : UserControl
    {
        private readonly List<InnFields> _groups = new List<InnFields>();
        private readonly Func<string, string, LmGatewayCredentials> _credentials;
        private bool _creating = true;
        private bool _fmuApiMode;
        private readonly ToolTip _summaryTip = new ToolTip();

        internal LmSetupEditor(IList<LmGatewayKkt> kkts, IDictionary<string, string> remote,
            Func<string, string, LmGatewayCredentials> credentials, bool fmuApiMode, bool restorePlacement, int firstOrdinal = 0, bool allowNewModule = true)
        {
            _credentials = credentials;
            Dock = DockStyle.Top;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Font = new Font("Segoe UI", 10F);
            ForeColor = OperatorTheme.Ink;
            var groups = new TableLayoutPanel {
                Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, RowCount = 0
            };
            groups.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            Controls.Add(groups);
            SortedDictionary<string, List<string>> byInn =
                new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
            if (kkts != null)
                foreach (LmGatewayKkt kkt in kkts)
                {
                    if (kkt == null) continue;
                    string inn = (kkt.KktInn ?? string.Empty).Trim();
                    List<string> serials;
                    if (!byInn.TryGetValue(inn, out serials))
                    {
                        serials = new List<string>();
                        byInn.Add(inn, serials);
                    }
                    string serial = (kkt.KktSerial ?? string.Empty).Trim();
                    if (serial.Length > 0 && !serials.Contains(serial)) serials.Add(serial);
                }
            foreach (KeyValuePair<string, List<string>> pair in byInn)
            {
                string endpoint;
                if (remote == null || !remote.TryGetValue(pair.Key, out endpoint))
                    endpoint = string.Empty;
                InnFields fields = new InnFields { Inn = pair.Key };
                _groups.Add(fields);
                groups.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                int row = groups.RowCount++;
                groups.Controls.Add(BuildGroup(fields, pair.Value, endpoint, restorePlacement, firstOrdinal + row, allowNewModule), 0, row);
            }


            FmuApiMode = fmuApiMode;
            _creating = false;
        }

        internal event Action InputsChanged;

        internal bool FmuApiMode
        {
            get { return _fmuApiMode; }
            set
            {
                _fmuApiMode = value;
                foreach (InnFields fields in _groups)
                    fields.Parameters.Visible = !value;
                OnInputsChanged();
            }
        }

        internal void UpdateKktSummary(IList<LmGatewayKkt> kkts, Func<string, string, string> organizationName)
        {
            foreach (InnFields fields in _groups)
            {
                var serials = new List<string>();
                string organization = null;
                foreach (LmGatewayKkt kkt in kkts)
                    if (kkt != null && kkt.KktInn == fields.Inn && !serials.Contains(kkt.KktSerial))
                    {
                        serials.Add(kkt.KktSerial);
                        if (string.IsNullOrEmpty(organization) && organizationName != null)
                            organization = organizationName(kkt.KktSerial, fields.Inn);
                    }
                SetSummary(fields, serials, organization);
            }
        }

        private void SetSummary(InnFields fields, IList<string> serials, string organization)
        {
            string inn = "ИНН " + (fields.Inn.Length == 0 ? "не указан" : fields.Inn);
            fields.Title.Text = string.IsNullOrEmpty(organization) ? inn : organization + " · " + inn;
            fields.Kkts.Text = serials.Count == 0 ? string.Empty : "ККТ: " + string.Join(", ", serials);
            _summaryTip.SetToolTip(fields.Title, fields.Title.Text);
            _summaryTip.SetToolTip(fields.Kkts, fields.Kkts.Text);
        }

        private void OnInputsChanged()
        {
            if (!_creating && InputsChanged != null) InputsChanged();
        }

        internal static void ClearCredentials(IDictionary<string, LmGatewayCredentials> credentials)
        {
            if (credentials == null) return;
            foreach (LmGatewayCredentials value in credentials.Values)
            {
                value.Login = string.Empty;
                value.Password = string.Empty;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _creating = true;
                foreach (InnFields fields in _groups)
                    ClearDraftCredentials(fields);
                _summaryTip.Dispose();
            }
            base.Dispose(disposing);
        }

        private Control BuildGroup(InnFields fields, IList<string> serials, string endpoint, bool restorePlacement, int ordinal, bool allowNewModule)
        {
            var group = new TableLayoutPanel {
                Name = "lm-group-" + fields.Inn, Dock = DockStyle.Top, AutoSize = true,
                ColumnCount = 1, Margin = new Padding(0, 0, 0, 5),
                Padding = new Padding(6, 3, 6, 2), BackColor = OperatorTheme.Soft
            };
            group.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            var header = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 3, Margin = Padding.Empty };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52F));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48F));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var identity = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Height = 36, Margin = Padding.Empty };
            identity.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            identity.RowStyles.Add(new RowStyle(SizeType.Percent, 50F));
            identity.RowStyles.Add(new RowStyle(SizeType.Percent, 50F));
            fields.Title.Font = new Font(Font, FontStyle.Bold);
            fields.Kkts.Name = "lm-kkts-" + fields.Inn;
            identity.Controls.Add(fields.Title, 0, 0);
            identity.Controls.Add(fields.Kkts, 0, 1);
            header.Controls.Add(identity, 0, 0);
            SetSummary(fields, serials, null);
            if (allowNewModule) OperatorTheme.Segments(fields.Placement, "Авто", "Готовый ЛМ", "Новый ЛМ");
            else OperatorTheme.Segments(fields.Placement, "На этом ПК", "Готовый ЛМ");
            fields.Placement.AccessibleName = "Размещение ЛМ для ИНН " + fields.Inn;
            fields.Placement.Name = "lm-placement-" + fields.Inn;
            fields.Placement.Height = 29;
            fields.Placement.Margin = Padding.Empty;
            fields.Placement.Dock = DockStyle.Fill;
            header.Controls.Add(fields.Placement, 1, 0);
            fields.Parameters.Name = "lm-parameters-" + fields.Inn;
            fields.Parameters.AccessibleName = "Учётные данные ЛМ для ИНН " + fields.Inn;
            OperatorTheme.Button(fields.Parameters, false);
            fields.Parameters.Height = 29;
            fields.Parameters.Click += delegate { EditCredentials(fields); };
            header.Controls.Add(fields.Parameters, 2, 0);
            group.Controls.Add(header, 0, 0);

            var endpointRow = new Panel { Dock = DockStyle.Top, Height = 38, Margin = Padding.Empty };
            TableLayoutPanel table = fields.EndpointFields;
            table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 72F));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 28F));
            AddField(table, 0, 0, "Адрес", fields.Host, "lm-host-" + fields.Inn);
            AddField(table, 2, 0, "Порт", fields.Port, "lm-port-" + fields.Inn);
            endpointRow.Controls.Add(table);
            endpointRow.Controls.Add(fields.LocalHint);
            group.Controls.Add(endpointRow, 0, 1);

            var errors = new TableLayoutPanel { Dock = DockStyle.Top, Height = Font.Height + 4,
                ColumnCount = 2, Margin = Padding.Empty };
            errors.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55F));
            errors.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45F));
            fields.HostError.Name = "lm-host-error-" + fields.Inn;
            fields.PortError.Name = "lm-port-error-" + fields.Inn;
            errors.Controls.Add(fields.HostError, 0, 0);
            errors.Controls.Add(fields.PortError, 1, 0);
            group.Controls.Add(errors, 0, 2);

            string host;
            int port;
            bool isRemote = LocalModuleTargetAddress.TryParseEndpoint(endpoint, out host, out port);
            if (isRemote)
            {
                fields.Host.Text = host;
                fields.Port.Text = port.ToString(CultureInfo.InvariantCulture);
                fields.SavedEndpoint = LocalModuleTargetAddress.Key(host, port);
            }
            else
            {
                fields.Host.Text = "127.0.0.1";
                if (ordinal == 0)
                    fields.Port.Text = LmGatewayDraftDefaults.TargetLmPort;
                else if (ordinal <= LocalModuleMsiIdentity.MaximumCloneOrdinal)
                    fields.Port.Text = LocalModuleMsiIdentity.ApiPortForClone(ordinal).ToString(CultureInfo.InvariantCulture);
            }
            fields.Placement.SelectIndex = isRemote && restorePlacement ? 1 : 0;
            fields.Placement.SelectIndexChanged += delegate { UpdateEndpoint(fields); OnInputsChanged(); };
            fields.Host.TextChanged += delegate { UpdateEndpoint(fields); OnInputsChanged(); };
            fields.Port.TextChanged += delegate { UpdateEndpoint(fields); OnInputsChanged(); };
            UpdateEndpoint(fields);
            return group;
        }

        private void EditCredentials(InnFields fields)
        {
            using (var dialog = new LmGatewayBindingDialog(string.Empty, fields.Inn,
                fields.Endpoint, editCredentials: true))
            {
                dialog.SetCredentials(fields.Credentials);
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                ClearDraftCredentials(fields);
                fields.Credentials = dialog.Credentials;
                OnInputsChanged();
            }
        }

        private static void ClearDraftCredentials(InnFields fields)
        {
            LmGatewayCredentials credentials = fields.Credentials;
            if (credentials == null) return;
            credentials.Login = string.Empty;
            credentials.Password = string.Empty;
        }

        private static void AddField(TableLayoutPanel table, int column, int row,
            string text, TextBox input, string name)
        {
            table.Controls.Add(new Label {
                Text = text, AutoSize = true, Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 4, 8, 4)
            }, column, row);
            input.Name = name;
            input.Dock = DockStyle.Top;
            input.Margin = new Padding(0, 2, 12, 4);
            table.Controls.Add(OperatorTheme.Input(input), column + 1, row);
        }

        internal bool NewModule { get { return _groups[0].Placement.SelectIndex == 2; } }

        internal void RestoreChoice(string endpoint, bool newModule = false)
        {
            var fields = _groups[0];
            string host;
            int port;
            bool existing = LocalModuleTargetAddress.TryParseEndpoint(endpoint, out host, out port);
            _creating = true;
            try
            {
                fields.SavedEndpoint = endpoint;
                if (existing)
                {
                    fields.Host.Text = host;
                    fields.Port.Text = port.ToString(CultureInfo.InvariantCulture);
                }
                fields.Placement.SelectIndex = newModule ? 2 : existing ? 1 : 0;
                fields.Endpoint = null;
                UpdateEndpoint(fields);
            }
            finally { _creating = false; }
            OnInputsChanged();
        }

        private void UpdateEndpoint(InnFields fields)
        {
            bool existing = fields.Placement.SelectIndex == 1;
            fields.EndpointFields.Visible = existing;
            fields.LocalHint.Visible = !existing;
            fields.LocalHint.Text = fields.Placement.SelectIndex == 2
                ? "При запуске настройки будет установлен отдельный ЛМ на этом ПК. Текущий ЛМ останется на месте."
                : string.IsNullOrEmpty(fields.SavedEndpoint)
                ? "Использовать подходящий ЛМ или установить его на этом ПК."
                : "Адрес и порт назначаются автоматически. Ранее указан ЛМ " + fields.SavedEndpoint + ".";
            _summaryTip.SetToolTip(fields.LocalHint, fields.LocalHint.Text);
            string endpoint = string.Empty;
            string hostError = null;
            string portError = null;
            if (fields.Placement.SelectIndex == 1)
            {
                string host = fields.Host.Text.Trim();
                int port;
                if (!LocalModuleTargetAddress.IsValidRemoteHost(host))
                    hostError = host.Length == 0 ? "Введите адрес ЛМ, например 127.0.0.1."
                        : "Укажите IPv4 или имя компьютера с ЛМ.";
                portError = LocalModuleTargetAddress.GetRemotePortError(fields.Port.Text.Trim().TrimEnd('/'), out port);
                endpoint = hostError == null && portError == null ? LocalModuleTargetAddress.Key(host, port) : null;
            }
            fields.HostError.Text = hostError ?? string.Empty;
            fields.HostError.Visible = hostError != null;
            fields.PortError.Text = portError ?? string.Empty;
            fields.PortError.Visible = portError != null;
            _summaryTip.SetToolTip(fields.HostError, hostError);
            _summaryTip.SetToolTip(fields.PortError, portError);
            string previousEndpoint = fields.Endpoint;
            fields.Endpoint = endpoint;
            if (string.Equals(endpoint, previousEndpoint, StringComparison.OrdinalIgnoreCase)) return;
            ClearDraftCredentials(fields);
            fields.Credentials = (endpoint != null && _credentials != null
                ? _credentials(fields.Inn, endpoint) : null) ?? LmGatewayCredentialDefaults.Create();
        }

        internal bool TryReadValues(out IDictionary<string, string> endpoints,
            out IDictionary<string, LmGatewayCredentials> credentials, out string problem)
        {
            endpoints = new Dictionary<string, string>(StringComparer.Ordinal);
            credentials = new Dictionary<string, LmGatewayCredentials>(StringComparer.Ordinal);
            problem = null;
            foreach (InnFields fields in _groups)
            {
                if (!LocalModuleMsiIdentity.IsInn(fields.Inn))
                    problem = "ИНН должен содержать 10 или 12 цифр. Проверьте регистрацию ККТ.";
                else if (fields.Endpoint == null)
                    problem = "ИНН " + fields.Inn + ". " +
                        (fields.HostError.Text.Length > 0 ? fields.HostError.Text : fields.PortError.Text);
                else if (!FmuApiMode && (string.IsNullOrWhiteSpace(fields.Credentials.Login) ||
                    string.IsNullOrWhiteSpace(fields.Credentials.Password)))
                    problem = "Для ИНН " + fields.Inn + " заполните логин и пароль ЛМ ЧЗ.";
                else
                {
                    endpoints.Add(fields.Inn, fields.Endpoint);
                    credentials.Add(fields.Inn, new LmGatewayCredentials {
                        Login = FmuApiMode ? "admin" : fields.Credentials.Login.Trim(),
                        Password = FmuApiMode ? "admin" : fields.Credentials.Password
                    });
                }
                if (problem != null)
                {
                    ClearCredentials(credentials);
                    return false;
                }
            }
            return _groups.Count > 0;
        }


        private sealed class InnFields
        {
            internal string Inn;
            internal string Endpoint;
            internal string SavedEndpoint;
            internal LmGatewayCredentials Credentials = LmGatewayCredentialDefaults.Create();
            internal readonly Label Title = new Label { Dock = DockStyle.Fill, AutoEllipsis = true };
            internal readonly Label Kkts = new Label { Dock = DockStyle.Fill, AutoEllipsis = true };
            internal readonly Label HostError = new Label {
                Dock = DockStyle.Fill, Margin = Padding.Empty, AutoEllipsis = true, ForeColor = OperatorTheme.Error };
            internal readonly Label PortError = new Label {
                Dock = DockStyle.Fill, Margin = Padding.Empty, AutoEllipsis = true, ForeColor = OperatorTheme.Error };
            internal readonly AntdUI.Segmented Placement = new OperatorSegments();
            internal readonly OperatorButton Parameters = new OperatorButton { AutoSize = true, Text = "Параметры…" };
            internal readonly TableLayoutPanel EndpointFields = new TableLayoutPanel {
                Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, Margin = Padding.Empty };
            internal readonly TextBox Host = new TextBox();
            internal readonly TextBox Port = new TextBox();
            internal readonly Label LocalHint = new Label {
                Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
        }
    }
}
