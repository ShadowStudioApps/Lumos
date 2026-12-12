using System;
using System.Windows.Forms;

namespace Prism
{
    sealed partial class MainForm
    {
        // Only these lighting values are copied. Device configuration, retries and
        // settings saves always use the committed settings instance.
        Settings draft;
        Settings DisplaySettings { get { return draft ?? settings; } }
        IEffect activeEffect;
        readonly Label previewState = new Label { Dock = DockStyle.Fill, AutoEllipsis = true,
            TextAlign = System.Drawing.ContentAlignment.MiddleLeft, UseMnemonic = false };
        readonly Label brightnessHint = new Label { Dock = DockStyle.Bottom, Height = Dpi.S(20),
            Font = new System.Drawing.Font("Segoe UI", 8.5f), ForeColor = LumosTheme.Muted,
            AutoEllipsis = true, TextAlign = System.Drawing.ContentAlignment.MiddleLeft };
        readonly LumosButton applyPreview = new LumosButton { Text = "Apply", Selected = true };
        readonly LumosButton cancelPreview = new LumosButton { Text = "Cancel" };

        Control PreviewActions()
        {
            var row = new Panel { Height = Dpi.S(44), Margin = new Padding(0, Dpi.S(8), 0, Dpi.S(12)) };
            applyPreview.Width = cancelPreview.Width = Dpi.S(86);
            applyPreview.Dock = cancelPreview.Dock = DockStyle.Right;
            row.Controls.Add(previewState);
            row.Controls.Add(brightnessHint);
            row.Controls.Add(cancelPreview);
            row.Controls.Add(new Panel { Width = Dpi.S(7), Dock = DockStyle.Right });
            row.Controls.Add(applyPreview);
            cancelPreview.Click += delegate { CancelPreview(); };
            applyPreview.Click += delegate { ApplyPreview(); };
            return row;
        }

        void SelectPreview(string id)
        {
            if (!effectCards.ContainsKey(id)) return;
            var candidate = softwareEffects.Find(e => IsEffect(e.Id, id));
            if (candidate == activeEffect)
            {
                CancelPreview();
                return;
            }
            if (draft == null)
                draft = new Settings { Brightness = settings.Brightness, Speed = settings.Speed,
                    Color = settings.Color, Off = false };
            draft.SoftwareEffect = id;
            SyncPreviewControls();
        }

        void SyncPreviewControls()
        {
            loading = true;
            try
            {
                brightness.Value = DisplaySettings.Brightness;
                speed.Value = DisplaySettings.Speed;
                UpdateColorButton();
            }
            finally { loading = false; }
            UpdateLightingControls();
        }

        void CancelPreview()
        {
            draft = null;
            SyncPreviewControls();
        }

        void ApplyPreview()
        {
            if (draft == null) return;
            if (showColor && hexBox.Text != CustomFiles.Hex(draft.Color) && !ApplyHex()) return;
            debounce.Stop();
            settings.SoftwareEffect = draft.SoftwareEffect;
            settings.Effect = Effect.Static;
            settings.Brightness = draft.Brightness;
            settings.Speed = draft.Speed;
            settings.Color = draft.Color;
            settings.Off = draft.Off;
            activeEffect = softwareEffects.Find(e => IsEffect(e.Id, settings.SoftwareEffect));
            lighting.UseEffects(softwareEffects);
            draft = null;
            ApplyNow();
        }
    }
}
