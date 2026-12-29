using Eto.Forms;
using Eto.Serialization.Xaml;
using System;
using System.Linq;
using System.Net;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using OpenTrace.Services;
using OpenTrace.Infrastructure;
using OpenTrace.UI.Forms;
using Resources = OpenTrace.Properties.Resources;

namespace OpenTrace.UI.Dialogs
{
    public partial class PreferencesDialog : Dialog
    {
        UserSettings userSettings = new UserSettings();

        public PreferencesDialog()
        {
            XamlReader.Load(this);
            ApplyUserSettings();

            // Windows 由于 WPF 限制，无法实现暗色模式，隐藏该功能
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                DropDown colorTheme = this.FindChild<DropDown>("colorTheme");
                if (colorTheme != null)
                {
                    colorTheme.Enabled = false;
                }
            }
        }

        private void ApplyUserSettings()
        {
            foreach (var setting in userSettings.GetType().GetProperties())
            {
                TextBox settingTextBox = this.FindChild<TextBox>(setting.Name);
                if (settingTextBox != null)
                {
                    settingTextBox.Text = (string)setting.GetValue(userSettings, null) ?? "";
                }
                CheckBox settingCheckBox = this.FindChild<CheckBox>(setting.Name);
                if (settingCheckBox != null)
                {
                    settingCheckBox.Checked = (bool)setting.GetValue(userSettings, null);
                }
                DropDown settingDropDown = this.FindChild<DropDown>(setting.Name);
                if (settingDropDown != null)
                {
                    settingDropDown.SelectedKey = (string)setting.GetValue(userSettings, null) ?? "";
                    if (settingDropDown.SelectedIndex < 0 && settingDropDown.Items.Count > 0)
                    {
                        settingDropDown.SelectedIndex = 0;
                    }
                }
                TextArea settingTextArea = this.FindChild<TextArea>(setting.Name);
                if (settingTextArea != null)
                {
                    settingTextArea.Text = (string)setting.GetValue(userSettings, null) ?? "";
                }
            }

            double gridSizePercent = UserSettings.gridSizePercentage * 100;
            if (double.IsNaN(gridSizePercent) || double.IsInfinity(gridSizePercent))
            {
                gridSizePercent = 50;
            }
            this.FindChild<NumericStepper>("gridSizePercentage").Value =
                Math.Max(10, Math.Min(90, gridSizePercent));
            this.FindChild<NumericStepper>("maskedHops").Value =
                Math.Max(0, Math.Min(30, UserSettings.maskedHops));
        }

        private void CancelButton_Click(object sender, EventArgs e)
        {
            Close();
        }
        private void SaveButton_Click(object sender, EventArgs e)
        {
            string previousNextTraceApiV4Token = UserSettings.NextTraceAPIV4Token;
            foreach (var setting in userSettings.GetType().GetProperties())
            {
                TextBox settingTextBox = this.FindChild<TextBox>(setting.Name);
                if (settingTextBox != null)
                {
                    setting.SetValue(userSettings, settingTextBox.Text ?? "");
                }
                CheckBox settingCheckBox = this.FindChild<CheckBox>(setting.Name);
                if (settingCheckBox != null)
                {
                    setting.SetValue(userSettings, settingCheckBox.Checked ?? false);
                }
                DropDown settingDropDown = this.FindChild<DropDown>(setting.Name);
                if (settingDropDown != null)
                {
                    setting.SetValue(userSettings, settingDropDown.SelectedKey ?? "");
                }
                TextArea settingTextArea = this.FindChild<TextArea>(setting.Name);
                if (settingTextArea != null)
                {
                    setting.SetValue(userSettings, settingTextArea.Text ?? "");
                }
            }
            UserSettings.NextTraceAPIV4Token =
                (UserSettings.NextTraceAPIV4Token ?? "").Trim();
            if (!string.Equals(
                previousNextTraceApiV4Token,
                UserSettings.NextTraceAPIV4Token,
                StringComparison.Ordinal))
            {
                // Manually entered tokens do not have expiry metadata from the
                // issuance page, so do not retain the previous token's expiry.
                UserSettings.NextTraceAPIV4TokenExpiresAt = "";
                UserSettings.NextTraceAPIV4TokenExpiryReminderDismissedFor = "";
            }
            double gridSizePercent = Math.Max(
                10,
                Math.Min(90, this.FindChild<NumericStepper>("gridSizePercentage").Value));
            UserSettings.gridSizePercentage = gridSizePercent / 100;
            UserSettings.maskedHops = Math.Max(
                0,
                Math.Min(30, (int)this.FindChild<NumericStepper>("maskedHops").Value));
            UserSettings.SaveSettings();
            IPDBLoader.Load();
            Close();
        }

        private void HandleMMDBSelect(object sender, EventArgs e)
        {
            using (var openFileDialog = new OpenFileDialog())
            {
                openFileDialog.Filters.Add(new FileFilter("MaxMind DB", ".mmdb"));
                openFileDialog.Filters.Add(new FileFilter("All Files", ".*"));
                openFileDialog.CheckFileExists = true;
                openFileDialog.MultiSelect = false;
                openFileDialog.Title = "Select MaxMind DB";

                if (openFileDialog.ShowDialog(this) == DialogResult.Ok &&
                    !string.IsNullOrWhiteSpace(openFileDialog.FileName))
                {
                    TextBox settingTextBox = this.FindChild<TextBox>("localDBPath");
                    settingTextBox.Text = openFileDialog.FileName;
                }
            }
        }

        private void HandleNextTraceSelect(object sender, EventArgs e)
        {
            using (var openFileDialog = new OpenFileDialog())
            {
                openFileDialog.Filters.Add(new FileFilter("NextTrace", ".exe"));
                openFileDialog.Filters.Add(new FileFilter("All Files", ".*"));
                openFileDialog.CheckFileExists = true;
                openFileDialog.MultiSelect = false;
                openFileDialog.Title = "Select NextTrace executable";

                if (openFileDialog.ShowDialog(this) == DialogResult.Ok &&
                    !string.IsNullOrWhiteSpace(openFileDialog.FileName))
                {
                    TextBox settingTextBox = this.FindChild<TextBox>("executablePath");
                    settingTextBox.Text = openFileDialog.FileName;
                }
            }
        }

        private void HandleNextTraceApiV4Token(object sender, EventArgs e)
        {
            try
            {
                using (var tokenDialog = new NextTraceApiV4TokenDialog())
                {
                    NextTraceApiV4TokenResult result = tokenDialog.ShowModal(this);
                    if (result == null || string.IsNullOrWhiteSpace(result.Token))
                        return;

                    TextBox tokenTextBox = this.FindChild<TextBox>("NextTraceAPIV4Token");
                    if (tokenTextBox != null)
                        tokenTextBox.Text = result.Token;

                    // Persist immediately so a token acquired through the embedded
                    // verification flow is not lost if Preferences is later closed
                    // with Cancel.
                    UserSettings.NextTraceAPIV4Token = result.Token;
                    UserSettings.NextTraceAPIV4TokenExpiresAt = result.ExpiresAt;
                    UserSettings.NextTraceAPIV4TokenExpiryReminderDismissedFor = "";
                    UserSettings.SaveSettings();
                }
            }
            catch (Exception exception)
            {
                MessageBox.Show(
                    this,
                    string.Format(Resources.NEXTTRACE_API_V4_ERROR_OPEN_PAGE, exception.Message),
                    Resources.NEXTTRACE_API_V4_DIALOG_TITLE,
                    MessageBoxButtons.OK,
                    MessageBoxType.Warning);
            }
        }

        private void HandleMMDBPreview(object sender, EventArgs e)
        {
            TextBox dbPathTextBox = this.FindChild<TextBox>("localDBPath");
            string dbPath = dbPathTextBox?.Text?.Trim();
            if (string.IsNullOrEmpty(dbPath))
            {
                return;
            }

            TextBox ipTextBox = this.FindChild<TextBox>("testMMDBIP");
            string testIpText = ipTextBox?.Text?.Trim();
            if (string.IsNullOrEmpty(testIpText))
            {
                return;
            }

            IPAddress testIp;
            if (!IPAddress.TryParse(testIpText, out testIp))
            {
                MessageBox.Show(
                    this,
                    $"Invalid IP address: {testIpText}",
                    Resources.LOCAL_MMDB_PREVIEW,
                    MessageBoxButtons.OK,
                    MessageBoxType.Warning);
                return;
            }

            Dictionary<string, object> result;
            try
            {
                using (var reader = new MaxMind.Db.Reader(dbPath))
                {
                    result = reader.Find<Dictionary<string, object>>(testIp);
                }
            }
            catch (Exception exception)
            {
                MessageBox.Show(
                    this,
                    $"Cannot load MMDB: {exception.Message}",
                    Resources.LOCAL_MMDB_PREVIEW,
                    MessageBoxButtons.OK,
                    MessageBoxType.Error);
                return;
            }

            if (result == null)
            {
                MessageBox.Show(
                    this,
                    $"No MMDB entry found for {testIp}.",
                    Resources.LOCAL_MMDB_PREVIEW,
                    MessageBoxButtons.OK,
                    MessageBoxType.Information);
                return;
            }

            using (var outputDialog = new TextOutputForm())
            {
                reduceResult(outputDialog, 0, result);
                outputDialog.ShowModal(this);
            }
        }

        private void reduceResult(TextOutputForm outputDialog, int depth, Dictionary<string, object> result)
        {
            var prefix = Enumerable.Range(1, depth).Aggregate("", (current, _) => current + "  ");
            foreach (var item in result)
            {
                if (item.Value is Dictionary<string, object>)
                {
                    outputDialog.AppendOutput(prefix + (item.Key + ": "));
                    reduceResult(outputDialog, depth + 1, (Dictionary<string, object>)item.Value);
                }
                else if (item.Value is List<object>)
                {
                    outputDialog.AppendOutput(prefix + (item.Key + ": "));
                    reduceResult(outputDialog, depth + 1, (List<object>)item.Value);
                }
                else
                {
                    outputDialog.AppendOutput(prefix + (item.Key + ": " + item.Value));
                }
            }
        }

        private void reduceResult(TextOutputForm outputDialog, int depth, List<object> result)
        {
            var prefix = Enumerable.Range(1, depth).Aggregate("", (current, _) => current + "  ");
            var i = 0;
            foreach (var item in result)
            {
                if (item is Dictionary<string, object>)
                {
                    outputDialog.AppendOutput(prefix + (i + ": "));
                    reduceResult(outputDialog, depth + 1, (Dictionary<string, object>)item);
                }
                else if (item is List<object>)
                {
                    outputDialog.AppendOutput(prefix + (i + ": "));
                    reduceResult(outputDialog, depth + 1, (List<object>)item);
                }
                else
                {
                    outputDialog.AppendOutput(prefix + item);
                }
                i++;
            }
        }

        private void SetTextBoxValue(string controlName, string value)
        {
            TextBox textBox = this.FindChild<TextBox>(controlName);
            if (textBox != null)
            {
                textBox.Text = value;
            }
        }

        private void HandleMMDBPreset(object sender, EventArgs e)
        {
            var setting = this.FindChild<DropDown>("localDBPreset");
            if (setting == null)
            {
                return;
            }

            switch (setting.SelectedKey)
            {
                case "geoip2-city":
                    SetTextBoxValue("localDBAddr", "{.country.names.zh-CN} {.subdivisions.0.names.zh-CN} {.city.names.zh-CN}");
                    SetTextBoxValue("localDBOrg", "");
                    SetTextBoxValue("localDBLat", "{.location.latitude}");
                    SetTextBoxValue("localDBLon", "{.location.longitude}");
                    SetTextBoxValue("localDBASN", "");
                    SetTextBoxValue("localDBHostname", "");
                    break;
                case "ipinfo-loc":
                    SetTextBoxValue("localDBAddr", "{.country} {.region} {.city}");
                    SetTextBoxValue("localDBOrg", "");
                    SetTextBoxValue("localDBLat", "{.lat}");
                    SetTextBoxValue("localDBLon", "{.lng}");
                    SetTextBoxValue("localDBASN", "");
                    SetTextBoxValue("localDBHostname", "");
                    break;
                case "ipinfo-org":
                    SetTextBoxValue("localDBAddr", "");
                    SetTextBoxValue("localDBOrg", "{.name} {.hosting} {.domain}");
                    SetTextBoxValue("localDBLat", "");
                    SetTextBoxValue("localDBLon", "");
                    SetTextBoxValue("localDBASN", "");
                    SetTextBoxValue("localDBHostname", "");
                    break;
                default:
                    return;
            }
        }
    }
}
