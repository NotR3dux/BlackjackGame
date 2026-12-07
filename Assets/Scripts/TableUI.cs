using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

public class TableUI : MonoBehaviour
{
    [Serializable]
    public class Seat
    {
        public Image background;
        public Text nameText;
        public Transform cardArea;
        public Text infoText;
    }

    public BlackjackGame game;

    public Seat[] seats;
    public Text dealerText;
    public Transform dealerCardArea;
    public Text infoText;

    public Button hitButton;
    public Button standButton;
    public Button startButton;
    public Button lessBetButton;
    public Button moreBetButton;

    // Host / Join (LAN)
    public Button hostButton;
    public Button joinButton;
    public InputField joinTextInput;

    public Vector2 cardSize = new Vector2(90, 126);
    public Color seatColor = new Color(0f, 0f, 0f, 0.35f);     // warna kursi default
    public Color turnColor = new Color(1f, 0.85f, 0f, 0.5f);   // warna kursi saat turn player pov

    public float disabledTextAlpha = 0.4f;

    bool needRefresh = true;
    bool wasOnline = false;
    Dictionary<string, Sprite> spriteCache = new Dictionary<string, Sprite>();

    void Awake()
    {
        hitButton.onClick.AddListener(game.Hit);
        standButton.onClick.AddListener(game.Stand);
        startButton.onClick.AddListener(game.StartRound);
        lessBetButton.onClick.AddListener(game.LessBet);
        moreBetButton.onClick.AddListener(game.MoreBet);

        hostButton.onClick.AddListener(() =>
        {
            string ip = game.HostGame();
            if (!string.IsNullOrEmpty(ip)) joinTextInput.text = ip;
        });
        joinButton.onClick.AddListener(() => game.JoinGame(joinTextInput.text));

        game.OnStateChanged += () => needRefresh = true;
    }

    void Update()
    {
        // Refresh juga saat status online berubah (host / join / disconnect)
        if (game.IsOnline != wasOnline)
        {
            wasOnline = game.IsOnline;
            needRefresh = true;
        }

        if (needRefresh)
        {
            needRefresh = false;
            Refresh();
        }
    }

    void Refresh()
    {
        // Dealer
        List<int> dealerCards = game.GetCards(BlackjackGame.DEALER_SEAT);
        ShowCards(dealerCardArea, dealerCards);
        dealerText.text = dealerCards.Count > 0 ? "DEALER   Score: " + BlackjackGame.GetScore(dealerCards) : "DEALER";

        // Seat 1 - Seat 4
        int mySeat = game.LocalSeat;
        for (int i = 0; i < seats.Length; i++)
        {
            if (game.IsSpawned && i < game.seats.Count && game.seats[i].isOccupied)
            {
                bool isTurn = game.phase.Value == GamePhase.PlayerTurn && game.turnSeat.Value == i;
                string name = (i == mySeat) ? $"Player {i + 1} (You)" : $"Player {i + 1}";
                ShowPlayer(seats[i], game.seats[i], game.GetCards(i), name, isTurn);
            }
            else
            {
                ShowEmptySeat(seats[i], i);
            }
        }

        infoText.text = GetInfoText(mySeat);

        // Buttons
        bool hasSeat = mySeat >= 0;
        bool myTurn = hasSeat && game.phase.Value == GamePhase.PlayerTurn && game.turnSeat.Value == mySeat;
        bool canBet = hasSeat && game.CanChangeBet;

        SetButton(hitButton, myTurn);
        SetButton(standButton, myTurn);
        SetButton(startButton, game.IsServer && game.IsSpawned && game.CanChangeBet);
        SetButton(lessBetButton, canBet && game.seats[mySeat].nextBet > BlackjackGame.BET_AMOUNT);
        SetButton(moreBetButton, canBet && game.seats[mySeat].nextBet + BlackjackGame.BET_AMOUNT <= game.seats[mySeat].money);

        // Host / Join cuma bisa diklik kalau belum online
        SetButton(hostButton, !game.IsOnline);
        SetButton(joinButton, !game.IsOnline);
    }

    void SetButton(Button button, bool isOn)
    {
        button.interactable = isOn;
        Text text = button.GetComponentInChildren<Text>();
        Color color = text.color;
        color.a = isOn ? 1f : disabledTextAlpha;
        text.color = color;
    }

    void ShowPlayer(Seat seat, BlackjackGame.SeatData data, List<int> cards, string playerName, bool isTurn)
    {
        seat.nameText.text = playerName;

        string info = "Money: " + data.money;
        info += "   Bet: " + (data.bet > 0 ? data.bet : data.nextBet);
        if (cards.Count > 0) info += "\nScore: " + BlackjackGame.GetScore(cards);
        info += "\n" + data.status;
        seat.infoText.text = info;

        seat.background.color = isTurn ? turnColor : seatColor;
        ShowCards(seat.cardArea, cards);
    }

    void ShowEmptySeat(Seat seat, int index)
    {
        seat.nameText.text = "Seat " + (index + 1);
        seat.infoText.text = "Empty";
        seat.background.color = seatColor;
        ShowCards(seat.cardArea, new List<int>());
    }

    string GetInfoText(int mySeat)
    {
        if (!string.IsNullOrEmpty(game.message)) return game.message;
        if (!game.IsSpawned) return "Click HOST to open a table (solo is ok), or type the host IP and click JOIN";
        if (mySeat < 0) return "Waiting for a seat...";

        BlackjackGame.SeatData me = game.seats[mySeat];
        bool roundOver = game.CanChangeBet;
        if (roundOver && me.money < BlackjackGame.BET_AMOUNT) return "Game Over";

        switch (game.phase.Value)
        {
            case GamePhase.Waiting:
                return game.IsServer ? "Your IP: " + game.hostIp + "   Click START when ready" : "Waiting for host to click START";
            case GamePhase.PlayerTurn:
                if (me.status == PlayerStatus.Waiting) return "You join next round";
                return game.turnSeat.Value == mySeat ? "Your Turn (Hit or Stand)" : $"Player {game.turnSeat.Value + 1} Turn";
            case GamePhase.DealerTurn:
                return "Dealer Turn";
            case GamePhase.Result:
                if (me.status == PlayerStatus.Win || me.status == PlayerStatus.Lose || me.status == PlayerStatus.Draw)
                    return "You " + me.status + "!";
                return "Round over";
        }
        return "";
    }

    void ShowCards(Transform area, List<int> cards)
    {
        foreach (Transform child in area) Destroy(child.gameObject);

        foreach (int card in cards)
        {
            GameObject cardObject = new GameObject("Card", typeof(RectTransform), typeof(Image));
            cardObject.transform.SetParent(area, false);
            cardObject.GetComponent<RectTransform>().sizeDelta = cardSize;
            cardObject.GetComponent<Image>().sprite = GetSprite(card);
        }
    }

    Sprite GetSprite(int card)
    {
        string spriteName = BlackjackGame.GetSpriteName(card);
        if (!spriteCache.ContainsKey(spriteName))
        {
            spriteCache[spriteName] = Resources.Load<Sprite>("Cards/" + spriteName);
        }
        return spriteCache[spriteName];
    }
}
