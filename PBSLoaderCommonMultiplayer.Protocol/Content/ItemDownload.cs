using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PBSLoaderCommonMultiplayer.Protocol.Validation;

namespace PBSLoaderCommonMultiplayer.Protocol.Content
{
    /// <summary>
    /// Onde fica o conteúdo baixado de cada servidor (decisão D9): <c>&lt;raiz&gt;/&lt;servidor&gt;/&lt;tipo&gt;/&lt;item&gt;</c>.
    /// Cada item tem a própria raiz, porque a instalação apaga dela o que saiu do manifesto; durante a sessão o jogo é
    /// apontado para a raiz do ônibus escolhido e para a do mapa.
    /// </summary>
    public static class ContentRoots
    {
        const string StagingFolder = ".preparo";

        /// <summary>
        /// Nome de pasta do servidor: 8 dígitos do hash de host e porta. Um nome de host chega a dezenas de caracteres, e
        /// cada um deles sai do limite de caminho que sobra para os arquivos do mapa.
        /// </summary>
        public static string ServerFolder(string host, int port)
        {
            string key = host.Trim().ToLowerInvariant() + ":" + port.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return ContentHash.Of(Encoding.UTF8.GetBytes(key)).Substring(0, 8);
        }

        /// <summary>Raiz do item. Nomes longos são compactados com hash curto para economizar espaço no MAX_PATH do Windows.</summary>
        public static string ItemRoot(string contentRoot, string serverFolder, ContentKind kind, string itemName)
        {
            if (!TextRules.IsSafeFileName(itemName)) throw new ContentRejectedException("bad item name");
            string kindFolder = kind switch
            {
                ContentKind.Bus => "onibus",
                ContentKind.Map => "mapas",
                _ => throw new ContentRejectedException("only buses and maps are installed"),
            };
            return Path.Combine(contentRoot, serverFolder, kindFolder, CompactFolderName(itemName));
        }

        const int MaxItemFolderChars = 20;

        static string CompactFolderName(string itemName)
        {
            if (itemName.Length <= MaxItemFolderChars) return itemName;
            string hash = ContentHash.Of(Encoding.UTF8.GetBytes(itemName.ToLowerInvariant())).Substring(0, 8);
            string prefix = itemName.Substring(0, MaxItemFolderChars - 9).TrimEnd(' ', '.');
            string compact = prefix.Length > 0 ? prefix + "_" + hash : "m_" + hash;
            return TextRules.IsSafeFileName(compact) ? compact : "m_" + hash;
        }

        /// <summary>Pasta, dentro do cache, dos pacotes de visualização.</summary>
        public const string VisualFolder = "visual";

        /// <summary>
        /// Pacote de visualização no cache. Fica pelo hash do manifesto, não pelo servidor: o mesmo LOD de dois servidores é o
        /// mesmo conteúdo. O preparo dele é <c>Staging(cacheRoot, VisualFolder, sha)</c>.
        /// </summary>
        public static string VisualRoot(string cacheRoot, string manifestSha256)
        {
            if (!ContentHash.IsWellFormed(manifestSha256)) throw new ContentRejectedException("malformed manifest hash");
            return Path.Combine(cacheRoot, VisualFolder, manifestSha256);
        }

        /// <summary>Preparo dos blocos de um item, apagado depois da instalação.</summary>
        public static string Staging(string contentRoot, string serverFolder, string manifestSha256)
        {
            if (!ContentHash.IsWellFormed(manifestSha256)) throw new ContentRejectedException("malformed manifest hash");
            return Path.Combine(contentRoot, serverFolder, StagingFolder, manifestSha256);
        }
    }

    /// <summary>O que falta para instalar um item, para mostrar ao jogador e pedir confirmação antes de baixar.</summary>
    public sealed record ItemPlan(ContentManifest Manifest, string ManifestSha256, FetchPlan Fetch, long BytesToWrite)
    {
        /// <summary>Nada a baixar nem a copiar.</summary>
        public bool UpToDate => Fetch.Files.All(f => f.Action is FileAction.Present or FileAction.SkipTooLong);

        /// <summary>
        /// Espaço que o disco precisa ter livre: os blocos no preparo e os arquivos gravados no destino, com folga de 5%
        /// para o sistema de arquivos.
        /// </summary>
        public long BytesNeeded => (long)((Fetch.ChunksToDownload.Sum(c => (long)c.Size) + BytesToWrite) * 1.05);
    }

    public sealed record InstallRecord(DateTime Utc, string Server, ContentKind Kind, string Name, string ManifestSha256, long BytesDownloaded,
        int Written, int Copied, string Outcome, string? Reason);

    /// <summary>Baixa e instala um item numa raiz do multiplayer: plano, conferência de espaço, blocos e instalação.</summary>
    public static class ItemDownload
    {
        public static async Task<ItemPlan> PlanAsync(ContentClient client, string manifestSha256, ContentKind expectedKind, string root,
            LocalContentIndex index, ChunkStaging staging, CancellationToken token)
        {
            ContentManifest manifest = await client.GetManifestAsync(manifestSha256, token).ConfigureAwait(false);
            if (manifest.Kind != expectedKind) throw new ContentRejectedException("manifest is not of the expected kind");
            FetchPlan fetch = FetchPlanner.Plan(manifest, root, index, staging);
            RejectIncompleteMap(expectedKind, fetch);
            long write = fetch.Files.Where(f => f.Action is FileAction.CopyLocal or FileAction.Download).Sum(f => f.File.Size);
            return new ItemPlan(manifest, manifestSha256, fetch, write);
        }

        /// <summary>
        /// Recusa o plano de um mapa que perderia arquivos pelo limite de caminho. Sem os tiles o jogador cai no vazio e sem
        /// os destinos as linhas somem; no ônibus, uma textura a menos ainda deixa dirigir, por isso ele segue tolerante.
        /// </summary>
        public static void RejectIncompleteMap(ContentKind kind, FetchPlan fetch)
        {
            if (kind != ContentKind.Map) return;
            List<FilePlan> skipped = fetch.Files.Where(f => f.Action == FileAction.SkipTooLong).ToList();
            if (skipped.Count > 0) throw new ContentPathTooLongException(skipped.Count, skipped[0].File.Path);
        }

        /// <summary>
        /// Espaço livre no disco de <paramref name="path"/>, ou <see cref="long.MaxValue"/> quando o sistema não informa
        /// (compartilhamento de rede, que o <see cref="DriveInfo"/> não aceita); aí a falta de espaço aparece na gravação.
        /// </summary>
        public static long FreeBytes(string path)
        {
            try
            {
                return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(path))!).AvailableFreeSpace;
            }
            catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException)
            {
                return long.MaxValue;
            }
        }

        /// <summary>
        /// Baixa os blocos que faltam e instala. Recusa antes de baixar se <paramref name="freeBytes"/> não cobre o
        /// <see cref="ItemPlan.BytesNeeded"/>. O preparo é apagado depois da instalação.
        /// </summary>
        public static async Task<InstallReport> RunAsync(ContentClient client, ItemPlan plan, string root, ChunkStaging staging, InstallOrigin origin,
            long freeBytes, IProgress<long>? progress, CancellationToken token)
        {
            if (freeBytes < plan.BytesNeeded) throw new ContentRejectedException("not enough free disk space");
            if (Directory.Exists(root) && !ContentInstaller.IsOwnedRoot(root) && Directory.EnumerateFileSystemEntries(root).Any())
                throw new ContentRejectedException("destination folder exists and was not created by multiplayer");
            await client.DownloadChunksAsync(plan.Fetch.ChunksToDownload, staging, progress, token).ConfigureAwait(false);
            ContentInstaller.PrepareOwnedRoot(root, plan.Manifest, origin);
            InstallReport report = ContentInstaller.Install(root, plan.Fetch, staging);
            staging.Clear();
            return report;
        }
    }

    /// <summary>Registro só acrescentado de cada instalação (<c>instalacoes.jsonl</c>), uma linha JSON por item.</summary>
    public static class InstallLog
    {
        public const string FileName = "instalacoes.jsonl";

        public static void Append(string folder, InstallRecord record)
        {
            Directory.CreateDirectory(folder);
            using var stream = new MemoryStream();
            using (var json = new Utf8JsonWriter(stream))
            {
                json.WriteStartObject();
                json.WriteString("utc", record.Utc.ToUniversalTime().ToString("O"));
                json.WriteString("server", record.Server);
                json.WriteString("kind", ManifestJson.KindName(record.Kind));
                json.WriteString("name", record.Name);
                json.WriteString("manifestSha256", record.ManifestSha256);
                json.WriteNumber("bytesDownloaded", record.BytesDownloaded);
                json.WriteNumber("written", record.Written);
                json.WriteNumber("copied", record.Copied);
                json.WriteString("outcome", record.Outcome);
                if (record.Reason != null) json.WriteString("reason", record.Reason);
                json.WriteEndObject();
            }
            stream.WriteByte((byte)'\n');
            using var file = new FileStream(Path.Combine(folder, FileName), FileMode.Append, FileAccess.Write, FileShare.Read);
            stream.WriteTo(file);
        }
    }
}
