using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace PBSLoaderCommonMultiplayer.Server.Update
{
    internal enum StartupAction
    {
        Continue,
        Restart,
        Stop,
    }

    /// <summary>Troca em andamento: a versão nova só deixa de ser pendente quando abre a porta (ADR-MP9, decisão 8).</summary>
    internal sealed record PendingUpdate(string Version, string Previous, int Starts, string[] Replaced, string[] Added);

    /// <summary>
    /// Troca os arquivos da instalação pela versão preparada, confirma a troca quando o servidor sobe e desfaz quando não
    /// sobe. Arquivo em uso nunca é apagado, só renomeado: no Windows o executável e as DLLs carregadas não podem ser
    /// apagados, mas podem mudar de nome.
    /// </summary>
    internal sealed class UpdateInstaller
    {
        public const int MaxUnconfirmedStarts = 2;

        static readonly JsonSerializerOptions PendingJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        readonly UpdateLayout _layout;
        readonly Version _current;
        readonly Action<string> _info;
        readonly Action<string> _warn;
        readonly Func<DateTime> _utcNow;

        public UpdateInstaller(UpdateLayout layout, Version current, Action<string> info, Action<string> warn, Func<DateTime> utcNow)
        {
            _layout = layout;
            _current = current;
            _info = info;
            _warn = warn;
            _utcNow = utcNow;
        }

        /// <summary>
        /// Primeira coisa da subida, antes até de ler o servidor.toml: conta mais uma subida da versão pendente e a desfaz
        /// quando ela já subiu <see cref="MaxUnconfirmedStarts"/> vezes sem abrir a porta.
        /// </summary>
        public StartupAction RecoverPending()
        {
            CleanStateFolder();
            return ReadPending() is PendingUpdate pending ? HandlePending(pending) : StartupAction.Continue;
        }

        public bool HasPendingSwap => File.Exists(_layout.PendingFile);

        /// <summary>Aplica na subida a versão já baixada, a não ser que a anterior ainda espere confirmação.</summary>
        public StartupAction ApplyStaged()
        {
            // Trocar de novo antes da confirmação descartaria a cópia da última versão que abriu a porta.
            if (HasPendingSwap || FindStaged() is not Version staged) return StartupAction.Continue;
            _info($"[Atualização] aplicando na subida a versão {ReleaseManifest.Format(staged)}, já baixada e conferida.");
            return Apply(staged) ? StartupAction.Restart : StartupAction.Continue;
        }

        /// <summary>
        /// Usado pelo supervisor, que ainda roda a versão de antes e vê o filho cair sem confirmar a nova. Devolve false se
        /// não havia troca pendente ou se algum arquivo não voltou.
        /// </summary>
        public bool RollBackPending(string reason) => ReadPending() is PendingUpdate pending && RollBack(pending, reason);

        /// <summary>A porta abriu: a versão atual deixa de ser pendente.</summary>
        public void Confirm()
        {
            if (ReadPending() is not PendingUpdate pending || pending.Version != ReleaseManifest.Format(_current)) return;
            DeletePending();
            _layout.AppendHistory(_utcNow(), "confirmada", ParseOr(pending.Previous), _current);
            _info($"[Atualização] versão {pending.Version} confirmada (antes: {pending.Previous}).");
        }

        /// <summary>Versão preparada mais nova que a atual e não recusada, ou null.</summary>
        public Version? FindStaged()
        {
            if (!Directory.Exists(_layout.StateFolder)) return null;
            HashSet<Version> refused = _layout.Refused();
            return Directory.EnumerateDirectories(_layout.StateFolder)
                .Select(path => ReleaseManifest.ParseVersion(Path.GetFileName(path)))
                .OfType<Version>()
                .Where(version => version > _current && !refused.Contains(version))
                .OrderByDescending(version => version)
                .FirstOrDefault();
        }

        /// <summary>
        /// Põe a versão preparada no lugar da atual. Falhando no meio, devolve os arquivos antigos e recusa a versão, para
        /// não tentar de novo a cada subida.
        /// </summary>
        public bool Apply(Version version)
        {
            string target = ReleaseManifest.Format(version);
            PendingUpdate? pending = null;
            try
            {
                string source = _layout.StagedFolder(version);
                string[] files = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories)
                    .Select(path => Path.GetRelativePath(source, path).Replace('\\', '/'))
                    .OrderBy(path => path, StringComparer.Ordinal)
                    .ToArray();
                DiscardPreviousCopy();
                string[] replaced = files.Where(relative => File.Exists(_layout.Installed(relative))).ToArray();
                pending = new PendingUpdate(target, ReleaseManifest.Format(_current), 0, replaced, files.Except(replaced).ToArray());
                WritePending(pending);
                foreach (string relative in replaced) MoveReplacing(_layout.Installed(relative), _layout.Previous(relative));
                foreach (string relative in files)
                {
                    string installed = _layout.Installed(relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(installed)!);
                    File.Copy(Path.Combine(source, relative), installed);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _warn($"[Atualização] a troca para {target} falhou ({e.Message}); voltando os arquivos de {ReleaseManifest.Format(_current)}. Atualize à mão.");
                // Sem tudo de volta, o pendente fica para a próxima subida tentar de novo.
                if (pending == null || Restore(pending)) DeletePending();
                _layout.Refuse(version);
                DeleteStaged(version);
                _layout.AppendHistory(_utcNow(), "falhou", _current, version, e.Message);
                return false;
            }
            DeleteStaged(version);
            _layout.AppendHistory(_utcNow(), "aplicada", _current, version);
            _info($"[Atualização] arquivos da versão {target} no lugar; os de {ReleaseManifest.Format(_current)} ficaram em {UpdateLayout.PreviousFolderName}/.");
            return true;
        }

        StartupAction HandlePending(PendingUpdate pending)
        {
            string current = ReleaseManifest.Format(_current);
            if (pending.Version == current)
            {
                if (pending.Starts < MaxUnconfirmedStarts)
                {
                    WritePending(pending with { Starts = pending.Starts + 1 });
                    return StartupAction.Continue;
                }
                _warn($"[Atualização] a versão {current} subiu {pending.Starts} vez(es) sem abrir a porta; voltando para {pending.Previous}.");
                return RollBack(pending, "não abriu a porta") ? StartupAction.Restart : StartupAction.Stop;
            }
            // Ainda é a versão antiga rodando: a troca parou no meio. Outra versão qualquer foi trocada à mão pelo operador.
            if (pending.Previous == current)
            {
                _warn($"[Atualização] a troca para {pending.Version} ficou pela metade; voltando os arquivos de {current}.");
                if (!Restore(pending)) return StartupAction.Continue;
                _layout.AppendHistory(_utcNow(), "desfeita", ParseOr(pending.Version), _current, "troca interrompida");
            }
            DeletePending();
            return StartupAction.Continue;
        }

        bool RollBack(PendingUpdate pending, string reason)
        {
            if (!Restore(pending)) return false;
            DeletePending();
            Version failed = ParseOr(pending.Version);
            _layout.Refuse(failed);
            _layout.AppendHistory(_utcNow(), "desfeita", failed, ParseOr(pending.Previous), reason);
            return true;
        }

        /// <summary>False se algum arquivo não voltou; aí o pendente fica, para a próxima subida tentar de novo.</summary>
        bool Restore(PendingUpdate pending)
        {
            int failed = 0;
            foreach (string relative in pending.Added)
            {
                failed += TryFile(() =>
                {
                    if (File.Exists(_layout.Installed(relative))) Discard(_layout.Installed(relative));
                });
            }
            foreach (string relative in pending.Replaced)
            {
                failed += TryFile(() =>
                {
                    if (File.Exists(_layout.Previous(relative))) MoveReplacing(_layout.Previous(relative), _layout.Installed(relative));
                });
            }
            if (failed == 0) return true;
            _warn($"[Atualização] {failed} arquivo(s) não voltaram; copie à mão de {_layout.PreviousFolder} e apague {_layout.PendingFile}.");
            return false;
        }

        int TryFile(Action action)
        {
            try
            {
                action();
                return 0;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _warn("[Atualização] " + e.Message);
                return 1;
            }
        }

        void MoveReplacing(string from, string to)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            if (File.Exists(to)) Discard(to);
            File.Move(from, to);
        }

        void Discard(string path)
        {
            Directory.CreateDirectory(_layout.DiscardFolder);
            File.Move(path, Path.Combine(_layout.DiscardFolder, Guid.NewGuid().ToString("N")));
        }

        void DiscardPreviousCopy()
        {
            if (!Directory.Exists(_layout.PreviousFolder)) return;
            foreach (string file in Directory.EnumerateFiles(_layout.PreviousFolder, "*", SearchOption.AllDirectories)) Discard(file);
        }

        /// <summary>Apaga o que der: descartados ainda carregados por outro processo ficam para a próxima subida.</summary>
        void CleanStateFolder()
        {
            if (!Directory.Exists(_layout.StateFolder)) return;
            if (Directory.Exists(_layout.DiscardFolder))
            {
                foreach (string file in Directory.EnumerateFiles(_layout.DiscardFolder)) TryDelete(() => File.Delete(file));
            }
            foreach (string folder in Directory.EnumerateDirectories(_layout.StateFolder))
            {
                string name = Path.GetFileName(folder);
                bool stale = UpdateLayout.IsPartialFolder(name)
                    || (ReleaseManifest.ParseVersion(name) is Version version && version <= _current);
                if (stale) TryDelete(() => Directory.Delete(folder, recursive: true));
            }
        }

        void DeleteStaged(Version version) => TryDelete(() => Directory.Delete(_layout.StagedFolder(version), recursive: true));

        static void TryDelete(Action delete)
        {
            try
            {
                delete();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Sobra em disco não impede a troca; a próxima subida tenta de novo.
            }
        }

        PendingUpdate? ReadPending()
        {
            if (!File.Exists(_layout.PendingFile)) return null;
            PendingUpdate? pending = null;
            try
            {
                pending = JsonSerializer.Deserialize<PendingUpdate>(File.ReadAllBytes(_layout.PendingFile), PendingJson);
            }
            catch (JsonException)
            {
            }
            if (pending != null && IsWellFormed(pending)) return pending;
            _warn($"[Atualização] {_layout.PendingFile} ilegível; ignorado.");
            DeletePending();
            return null;
        }

        static bool IsWellFormed(PendingUpdate pending) =>
            ReleaseManifest.ParseVersion(pending.Version) != null
            && ReleaseManifest.ParseVersion(pending.Previous) != null
            && pending.Replaced != null && pending.Added != null
            && pending.Replaced.Concat(pending.Added).All(path => path != null && ReleaseArchive.IsSafeRelativePath(path));

        void WritePending(PendingUpdate pending)
        {
            Directory.CreateDirectory(_layout.StateFolder);
            string temporary = _layout.PendingFile + ".tmp";
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(pending, PendingJson));
            File.Move(temporary, _layout.PendingFile, overwrite: true);
        }

        void DeletePending() => File.Delete(_layout.PendingFile);

        Version ParseOr(string text) => ReleaseManifest.ParseVersion(text) ?? _current;
    }
}
