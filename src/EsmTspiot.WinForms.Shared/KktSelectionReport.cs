using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace EsmTspiot.WinForms.Shared
{
    public sealed class KktSelectionReport
    {
        private readonly Label _headline;
        private readonly Label _caption;
        private readonly Dictionary<string, Check> _checks = new Dictionary<string, Check>(StringComparer.Ordinal);
        private string _serial;
        private string _endpoints;

        public KktSelectionReport(Label headline, Label caption)
        {
            _headline = headline;
            _caption = caption;
        }

        internal bool HasResult { get { return SelectedCheck() != null; } }

        public string SelectedDetails
        {
            get
            {
                Check check = SelectedCheck();
                return check == null ? null : check.Details + Environment.NewLine + Environment.NewLine +
                    "Время операции: " + check.Time.ToString("HH:mm:ss") + check.Endpoints;
            }
        }

        public void Select(string serial, string lm, string controller)
        {
            _serial = serial;
            _endpoints = "Выбранный ЛМ: " + lm + Environment.NewLine + "Контроллер: " + controller;
            UpdateSummary();
        }

        public void Record(string serial, string operation, string result, string report)
        {
            _checks[serial] = new Check {
                Operation = operation, Result = result, Details = report, Time = DateTime.Now,
                Endpoints = serial == _serial ? Environment.NewLine + _endpoints : string.Empty
            };
            if (_serial == serial) UpdateSummary();
        }

        public void Clear()
        {
            _checks.Clear();
            Select(null, null, null);
        }

        private Check SelectedCheck()
        {
            Check check;
            return !string.IsNullOrEmpty(_serial) && _checks.TryGetValue(_serial, out check) ? check : null;
        }

        private void UpdateSummary()
        {
            Check check = SelectedCheck();
            string selected = string.IsNullOrEmpty(_serial) ? "Выберите кассу в таблице" : "ККТ " + _serial;
            _headline.Text = check == null ? selected : check.Result;
            _caption.Text = check == null ? string.Empty : check.Operation + " · " + check.Time.ToString("HH:mm") + " · " + selected;
            _caption.Visible = check != null;
        }

        private sealed class Check
        {
            internal string Endpoints;
            internal string Operation;
            internal string Result;
            internal string Details;
            internal DateTime Time;
        }
    }
}
