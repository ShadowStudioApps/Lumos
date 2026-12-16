using System;
using System.IO;
using System.Windows.Forms;

namespace Prism
{
    sealed partial class MainForm
    {
        const string EffectFilter = "Lumos effect (*.json)|*.json";
        readonly Label transferError = LumosLayout.MakeBanner();

        void ChooseImport()
        {
            Transfer("import", delegate
            {
                using (var dialog = new OpenFileDialog {
                    Title = "Import effect", Filter = EffectFilter, DefaultExt = "json", RestoreDirectory = true
                })
                {
                    if (dialog.ShowDialog(this) == DialogResult.OK) ImportEffect(dialog.FileName);
                }
            });
        }

        void ImportEffect(string path)
        {
            // Validate the whole file before offering to replace anything. Never edit
            // the file selected in the picker just because it supplied the definition.
            var incoming = CustomFiles.ReadImport(path, softwareEffects);
            var existing = softwareEffects.Find(e => IsEffect(e.Id, incoming.Id)) as CustomEffect;
            string id = incoming.Id;
            string name = incoming.Name;
            string target = null;
            if (existing != null)
            {
                var choice = AskAction("Effect already exists",
                    "This file has the same ID as \u201c" + existing.Name +
                    "\u201d. Replace its settings or keep both effects with separate IDs?",
                    "Replace", "Keep copy");
                if (choice == DialogResult.Yes) target = existing.FilePath;
                else if (choice == DialogResult.No)
                {
                    id = Guid.NewGuid().ToString();
                    name = CopyName(name);
                }
                else return;
            }
            var effect = new CustomEffect(id, name, incoming.Type, incoming.Stops, incoming.Backward,
                incoming.Size, incoming.SpeedFactor, incoming.UsesPickedColor, target);
            CustomFiles.Save(effect);
            RefreshCustom(id);
        }

        string CopyName(string original)
        {
            var existing = new System.Collections.Generic.List<string>(softwareEffects.Count);
            foreach (var effect in softwareEffects) existing.Add(effect.Name);
            return EffectEditor.UniqueName(original, existing);
        }

        void ChooseExport(CustomEffect effect)
        {
            Transfer("export", delegate
            {
                string name = effect.Name;
                foreach (char invalid in Path.GetInvalidFileNameChars()) name = name.Replace(invalid, '_');
                using (var dialog = new SaveFileDialog {
                    Title = "Export effect", Filter = EffectFilter, DefaultExt = "json", AddExtension = true,
                    FileName = name + ".json", OverwritePrompt = true, RestoreDirectory = true
                })
                {
                    if (dialog.ShowDialog(this) == DialogResult.OK) CustomFiles.Export(effect, dialog.FileName);
                }
            });
        }

        void Transfer(string operation, Action run)
        {
            LumosLayout.SetBanner(transferError, "");
            try { run(); }
            catch (Exception ex)
            {
                string reason = ex.Message.Replace('\r', ' ').Replace('\n', ' ');
                string message = "Could not " + operation + " effect. " + reason.Substring(0, Math.Min(reason.Length, 240));
                Log.Problem("Effect " + operation, message);
                LumosLayout.SetBanner(transferError, message);
                RevealEffectControl(transferError);
            }
        }
    }
}
