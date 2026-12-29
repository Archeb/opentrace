using Eto.Forms;
using Eto.Serialization.Xaml;
using System;

namespace OpenTrace.UI.Forms
{
    public partial class TextOutputForm : Dialog
    {
        private TextArea OutputContainer;

        public TextOutputForm()
        {
            XamlReader.Load(this);
            OutputContainer = this.FindChild<TextArea>("OutputContainer");
        }

        private void CloseButton_Click(object sender, EventArgs e)
        {
            Close();
        }

        public void AppendOutput(string Output)
        {
            OutputContainer.Text += Output + Environment.NewLine;
        }

        public void ClearOutput()
        {
            OutputContainer.Text = "";
        }
    }
}
