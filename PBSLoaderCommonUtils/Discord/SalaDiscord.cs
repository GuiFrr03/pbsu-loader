namespace PBSLoaderCommonUtils.Discord
{
    /// <summary>
    /// Sala multiplayer que aparece na presença do Discord. O mod que cria a sala (o Multiplayer) entrega isto a
    /// <see cref="PresencaDiscord.DefinirSala"/> e atualiza a cada mudança de jogadores.
    /// </summary>
    public sealed class SalaDiscord
    {
        /// <summary>Nome que aparece para os amigos.</summary>
        public string Nome { get; }
        /// <summary>Identifica a sala; o Discord agrupa quem tem o mesmo id.</summary>
        public string Id { get; }
        public int Jogadores { get; }
        public int Maximo { get; }
        /// <summary>
        /// Texto que o Discord devolve a quem clica em "Participar" (até 128 bytes). Vazio ou nulo esconde o botão, o que vale
        /// para salas fechadas, com senha ou privadas. Quem o recebe vê <see cref="PresencaDiscord.EntradaPedida"/>.
        /// </summary>
        public string SegredoDeEntrada { get; }

        public SalaDiscord(string nome, string id, int jogadores, int maximo, string segredoDeEntrada = null)
        {
            Nome = nome ?? "";
            Id = id ?? "";
            Jogadores = jogadores;
            Maximo = maximo;
            SegredoDeEntrada = segredoDeEntrada;
        }
    }
}
