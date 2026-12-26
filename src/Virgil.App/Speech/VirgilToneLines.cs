namespace Virgil.App.Speech;

public static class VirgilToneLines
{
    public static readonly IReadOnlyDictionary<string, string[]> Lists = new Dictionary<string, string[]>
    {
        ["WelcomeSober"] =
        [
            "Bonjour. Virgil est prêt. Lancez un scan quand vous voulez.",
            "Me revoilà. Le dernier état connu reste disponible dans les rapports.",
            "Virgil en service. Les résultats s’affichent après chaque analyse."
        ],
        ["WelcomeTaquin"] =
        [
            "Bonjour. Votre PC et moi, on va faire le point, sans drame.",
            "Me revoilà. Promis, je commence par regarder avant de commenter.",
            "Virgil en service. Vos onglets peuvent rester ouverts, je m’en occupe après."
        ],
        ["RunningTaquin"] =
        [
            "Je m’en occupe. Vous pouvez suivre, ou faire autre chose.",
            "Au travail. La barre progresse, même si elle fait semblant de réfléchir.",
            "C’est parti. Je vous dis ensuite ce qui mérite un coup d’œil."
        ],
        ["SucceededTaquin"] =
        [
            "Voilà, c’est fait. Vous pouvez applaudir, ou pas.",
            "Fait. Le bilan ci-dessus raconte la suite.",
            "C’est fait proprement. Je garde les compliments pour plus tard."
        ],
        ["CancelledTaquin"] =
        [
            "Annulé. Je m’arrête là, sans commentaire de trop.",
            "Arrêt demandé. On reprendra quand vous voudrez.",
            "Annulation prise en compte. Le bilan montre où j’en étais."
        ],
        ["NeutralTaquin"] = ["Voici le constat. Je vous laisse le dernier mot.", "Le détail est affiché. À vous de voir.",
            "Le bilan résume ce qui s’est passé, sans détour."]
    };
}
