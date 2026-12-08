using Carrier.App.ViewModels;

namespace Carrier.App.Services;

/// <summary>
/// Demonstration content shown while no device transport exists.
/// Mirrors the "A · Fluent" design proposal. Remove once real storage is wired in.
/// </summary>
internal static class SampleData
{
    public static IEnumerable<ConversationViewModel> CreateConversations()
    {
        var ana = new ConversationViewModel
        {
            Name = "Ana Ribeiro",
            Address = "A3F2091C",
            IsVerified = true,
            Reachability = "2 saltos · visto há 2 min",
            LastMessage = "Enviando mapa.jpg…",
            LastActivity = "14:05",
        };
        ana.Messages.Add(new MessageViewModel { Direction = MessageDirection.Incoming, Text = "Chegou aqui na trilha. Sinal fraco, mas passou.", Meta = "14:02 · via 2 saltos" });
        ana.Messages.Add(new MessageViewModel { Direction = MessageDirection.Outgoing, Text = "Boa! Testando o alcance com SF9 agora.", Meta = "14:03 · Entregue" });
        ana.Messages.Add(new MessageViewModel { Direction = MessageDirection.Incoming, Kind = MessageKind.Image, FileName = "trilha.jpg", Meta = "14:04 · trilha.jpg · 3,1 KB" });
        ana.Messages.Add(new MessageViewModel
        {
            Direction = MessageDirection.Outgoing,
            Kind = MessageKind.Transfer,
            FileName = "mapa.jpg",
            Progress = 53,
            ProgressText = "Enviando · pedaço 8 de 15 · ~20 s",
            Meta = "2,8 KB",
        });

        var group = new ConversationViewModel
        {
            Name = "Grupo Trilha",
            Address = "7E21C0B4",
            IsGroup = true,
            IsVerified = true,
            Reachability = "5 membros",
            LastMessage = "Bruno: alguém me ouve no pico?",
            LastActivity = "13:48",
            UnreadCount = 3,
        };
        group.Messages.Add(new MessageViewModel { Direction = MessageDirection.Incoming, Text = "Bruno: alguém me ouve no pico?", Meta = "13:48 · via 3 saltos" });

        var bruno = new ConversationViewModel
        {
            Name = "Bruno Costa",
            Address = "B21E77A0",
            IsVerified = true,
            Reachability = "1 salto · visto há 40 min",
            LastMessage = "Recebi, valeu.",
            LastActivity = "12:10",
        };
        bruno.Messages.Add(new MessageViewModel { Direction = MessageDirection.Incoming, Text = "Recebi, valeu.", Meta = "12:10 · direto" });

        var marina = new ConversationViewModel
        {
            Name = "Marina Alves",
            Address = "4D07E1F2",
            IsVerified = true,
            Reachability = "fora de alcance",
            LastMessage = "Chave verificada",
            LastActivity = "Ontem",
        };

        var rafael = new ConversationViewModel
        {
            Name = "Rafael",
            Address = "E9105A3C",
            Reachability = "fora de alcance",
            LastMessage = "Testa o SF12 amanhã?",
            LastActivity = "Seg",
        };
        rafael.Messages.Add(new MessageViewModel { Direction = MessageDirection.Incoming, Text = "Testa o SF12 amanhã?", Meta = "Seg 18:20 · via 1 salto" });

        return [ana, group, bruno, marina, rafael];
    }
}
