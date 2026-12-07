using System;
using System.Collections;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using UnityEngine;

// Server (host) yang atur semua game. Client cuma kirim RPC (Hit, Stand, dll)
// dan baca data dari NetworkVariable / NetworkList.
public class BlackjackGame : NetworkBehaviour
{
    // GAME SETTINGS
    public const int TARGET_SCORE = 21;
    public const int DEALER_STOP = TARGET_SCORE - 4;    // dealer berhenti ambil kartu di 17
    public const int START_MONEY = 1000;
    public const int BET_AMOUNT = 100;                  // default value bet
    public const float DEALER_DELAY = 1f;               // jeda dealer ambil kartu
    public const int HIDDEN_CARD = -1;
    public const int MAX_SEATS = 4;
    public const int DEALER_SEAT = 4;                   // kartu dengan seat 4 = kartu dealer
    public const ushort PORT = 7777;

    static readonly string[] SUITS = { "clubs", "diamonds", "hearts", "spades" };
    static readonly string[] RANKS = { "A", "2", "3", "4", "5", "6", "7", "8", "9", "10", "J", "Q", "K" };

    // Data 1 kursi
    public struct SeatData : INetworkSerializeByMemcpy, IEquatable<SeatData>
    {
        public bool isOccupied;
        public ulong clientId;      // player yang duduk di kursi ini
        public int money;
        public int bet;
        public int nextBet;
        public PlayerStatus status;

        public bool Equals(SeatData other)
        {
            return isOccupied == other.isOccupied && clientId == other.clientId && money == other.money
                && bet == other.bet && nextBet == other.nextBet && status == other.status;
        }
    }

    // 1 kartu di meja. seat 0-3 = player, seat 4 = dealer
    public struct TableCard : INetworkSerializeByMemcpy, IEquatable<TableCard>
    {
        public int seat;
        public int id;

        public bool Equals(TableCard other) => seat == other.seat && id == other.id;
    }

    // NETWORK DATA: yang boleh ubah cuma server, client otomatis dapat update
    public NetworkVariable<GamePhase> phase = new NetworkVariable<GamePhase>(GamePhase.Waiting);
    public NetworkVariable<int> turnSeat = new NetworkVariable<int>(-1);   // giliran kursi mana (-1 = tidak ada)
    public NetworkList<SeatData> seats;
    public NetworkList<TableCard> cards;

    // Data lokal (tidak dikirim)
    List<int> deck = new List<int>();
    int dealerHiddenCard;           // kartu dealer yg ketutup, cuma server yg tahu
    public string message = "";     // pesan koneksi untuk UI
    public string hostIp = "";

    public event Action OnStateChanged;

    void Awake()
    {
        // NetworkList harus dibuat di Awake
        seats = new NetworkList<SeatData>();
        cards = new NetworkList<TableCard>();
    }

    void Start()
    {
        NetworkManager.Singleton.OnClientConnectedCallback += OnClientConnected;
        NetworkManager.Singleton.OnClientDisconnectCallback += OnClientDisconnected;
        Changed();
    }

    public override void OnDestroy()
    {
        if (NetworkManager.Singleton != null)
        {
            NetworkManager.Singleton.OnClientConnectedCallback -= OnClientConnected;
            NetworkManager.Singleton.OnClientDisconnectCallback -= OnClientDisconnected;
        }
        base.OnDestroy();
    }

    public override void OnNetworkSpawn()
    {
        // Kalau ada data berubah, kasih tau UI
        phase.OnValueChanged += OnPhaseChanged;
        turnSeat.OnValueChanged += OnTurnChanged;
        seats.OnListChanged += OnSeatsChanged;
        cards.OnListChanged += OnCardsChanged;

        if (IsServer)
        {
            // Siapkan meja kosong, lalu host duduk di Seat 1
            seats.Clear();
            for (int i = 0; i < MAX_SEATS; i++) seats.Add(EmptySeat());
            cards.Clear();
            phase.Value = GamePhase.Waiting;
            turnSeat.Value = -1;
            AddPlayer(NetworkManager.LocalClientId);
        }
        Changed();
    }

    public override void OnNetworkDespawn()
    {
        phase.OnValueChanged -= OnPhaseChanged;
        turnSeat.OnValueChanged -= OnTurnChanged;
        seats.OnListChanged -= OnSeatsChanged;
        cards.OnListChanged -= OnCardsChanged;
        StopAllCoroutines();
        Changed();
    }

    void OnPhaseChanged(GamePhase oldValue, GamePhase newValue) => Changed();
    void OnTurnChanged(int oldValue, int newValue) => Changed();
    void OnSeatsChanged(NetworkListEvent<SeatData> e) => Changed();
    void OnCardsChanged(NetworkListEvent<TableCard> e) => Changed();

    void Changed()
    {
        OnStateChanged?.Invoke();
    }

    // CONNECTION (Host / Join)

    public string HostGame()
    {
        UnityTransport transport = NetworkManager.Singleton.GetComponent<UnityTransport>();
        transport.SetConnectionData("127.0.0.1", PORT, "0.0.0.0");   // 0.0.0.0 = terima dari semua laptop di LAN

        if (NetworkManager.Singleton.StartHost())
        {
            hostIp = GetLocalIp();
            message = "";
        }
        else message = "Host failed. Port " + PORT + " already used?";

        Changed();
        return hostIp;
    }

    public void JoinGame(string ip)
    {
        ip = ip.Trim();
        if (!IPAddress.TryParse(ip, out _)) { message = "Wrong IP format. Example: 192.168.1.5"; Changed(); return; }

        UnityTransport transport = NetworkManager.Singleton.GetComponent<UnityTransport>();
        transport.SetConnectionData(ip, PORT);

        message = NetworkManager.Singleton.StartClient() ? "Connecting to " + ip + "..." : "Join failed.";
        Changed();
    }

    public bool IsOnline => NetworkManager.Singleton != null && NetworkManager.Singleton.IsListening;

    void OnClientConnected(ulong clientId)
    {
        if (IsServer) AddPlayer(clientId);
        else { message = ""; Changed(); }
    }

    void OnClientDisconnected(ulong clientId)
    {
        if (IsServer)
        {
            RemovePlayer(clientId);
            return;
        }

        // Client: koneksi ke host putus / ditolak
        string reason = NetworkManager.Singleton.DisconnectReason;
        message = string.IsNullOrEmpty(reason) ? "Connection to host lost." : reason;
        Changed();
    }

    void AddPlayer(ulong clientId)
    {
        if (!IsSpawned || FindSeat(clientId) >= 0) return;   // sudah punya kursi

        for (int i = 0; i < MAX_SEATS; i++)
        {
            if (!seats[i].isOccupied)
            {
                SeatData seat = EmptySeat();
                seat.isOccupied = true;
                seat.clientId = clientId;
                seats[i] = seat;
                return;
            }
        }

        // Meja penuh, tolak player
        NetworkManager.Singleton.DisconnectClient(clientId, "The table is full (max 4).");
    }

    void RemovePlayer(ulong clientId)
    {
        if (!IsSpawned) return;
        int s = FindSeat(clientId);
        if (s < 0) return;

        seats[s] = EmptySeat();
        RemoveCards(s);
        if (phase.Value == GamePhase.PlayerTurn && turnSeat.Value == s) NextTurn(s);
    }

    // HELPERS

    static SeatData EmptySeat()
    {
        return new SeatData { money = START_MONEY, nextBet = BET_AMOUNT, status = PlayerStatus.Waiting };
    }

    public int FindSeat(ulong clientId)
    {
        if (!IsSpawned) return -1;
        for (int i = 0; i < seats.Count; i++)
            if (seats[i].isOccupied && seats[i].clientId == clientId) return i;
        return -1;
    }

    // Kursi kita sendiri (-1 kalau belum duduk)
    public int LocalSeat => IsSpawned ? FindSeat(NetworkManager.LocalClientId) : -1;

    // Ambil semua kartu milik 1 kursi (atau dealer)
    public List<int> GetCards(int seat)
    {
        List<int> result = new List<int>();
        if (!IsSpawned) return result;
        foreach (TableCard card in cards)
            if (card.seat == seat) result.Add(card.id);
        return result;
    }

    void AddCard(int seat, int id)
    {
        cards.Add(new TableCard { seat = seat, id = id });
    }

    void RemoveCards(int seat)
    {
        for (int i = cards.Count - 1; i >= 0; i--)
            if (cards[i].seat == seat) cards.RemoveAt(i);
    }

    public bool CanChangeBet => phase.Value == GamePhase.Waiting || phase.Value == GamePhase.Result;

    // BUTTONS (dipanggil dari UI, lalu kirim RPC ke server)

    public void Hit() { if (IsSpawned) HitRpc(); }
    public void Stand() { if (IsSpawned) StandRpc(); }
    public void LessBet() { if (IsSpawned) ChangeBetRpc(-BET_AMOUNT); }
    public void MoreBet() { if (IsSpawned) ChangeBetRpc(BET_AMOUNT); }

    public void StartRound()
    {
        if (IsServer && IsSpawned) StartRoundServer();
    }

    // RPC: jalan di server. Server cek dulu apa benar giliran player itu.

    [Rpc(SendTo.Server)]
    void HitRpc(RpcParams rpcParams = default)
    {
        int s = FindSeat(rpcParams.Receive.SenderClientId);
        if (phase.Value != GamePhase.PlayerTurn || turnSeat.Value != s) return;

        AddCard(s, DrawCard());
        int score = GetScore(GetCards(s));
        if (score > TARGET_SCORE) { SetStatus(s, PlayerStatus.Bust); NextTurn(s); }
        else if (score == TARGET_SCORE) { SetStatus(s, PlayerStatus.Blackjack); NextTurn(s); }
    }

    [Rpc(SendTo.Server)]
    void StandRpc(RpcParams rpcParams = default)
    {
        int s = FindSeat(rpcParams.Receive.SenderClientId);
        if (phase.Value != GamePhase.PlayerTurn || turnSeat.Value != s) return;

        SetStatus(s, PlayerStatus.Stand);
        NextTurn(s);
    }

    [Rpc(SendTo.Server)]
    void ChangeBetRpc(int amount, RpcParams rpcParams = default)
    {
        int s = FindSeat(rpcParams.Receive.SenderClientId);
        if (s < 0 || !CanChangeBet) return;
        if (amount != BET_AMOUNT && amount != -BET_AMOUNT) return;   // cuma boleh +100 / -100

        SeatData seat = seats[s];
        int newBet = seat.nextBet + amount;
        if (newBet < BET_AMOUNT || newBet > seat.money) return;
        seat.nextBet = newBet;
        seats[s] = seat;   // struct: ubah copy-nya, lalu simpan balik ke list
    }

    void SetStatus(int s, PlayerStatus status)
    {
        SeatData seat = seats[s];
        seat.status = status;
        seats[s] = seat;
    }

    // GAME FLOW (cuma jalan di server)

    void StartRoundServer()
    {
        if (!CanChangeBet) return;

        // Cek ada yang bisa bet atau tidak
        bool anyPlayer = false;
        for (int i = 0; i < MAX_SEATS; i++)
            if (seats[i].isOccupied && seats[i].money >= seats[i].nextBet) anyPlayer = true;
        if (!anyPlayer) return;

        NewDeck();
        cards.Clear();

        for (int i = 0; i < MAX_SEATS; i++)
        {
            SeatData seat = seats[i];
            if (seat.isOccupied && seat.money >= seat.nextBet)
            {
                seat.money -= seat.nextBet;
                seat.bet = seat.nextBet;
                AddCard(i, DrawCard());
                AddCard(i, DrawCard());
                seat.status = GetScore(GetCards(i)) == TARGET_SCORE ? PlayerStatus.Blackjack : PlayerStatus.Playing;
            }
            else
            {
                seat.bet = 0;
                seat.status = PlayerStatus.Waiting;
            }
            seats[i] = seat;
        }

        // Dealer: 1 kartu kebuka, 1 ketutup (client cuma lihat -1)
        AddCard(DEALER_SEAT, DrawCard());
        dealerHiddenCard = DrawCard();
        AddCard(DEALER_SEAT, HIDDEN_CARD);

        phase.Value = GamePhase.PlayerTurn;
        NextTurn(-1);
    }

    void NextTurn(int current)
    {
        for (int next = current + 1; next < MAX_SEATS; next++)
        {
            if (seats[next].isOccupied && seats[next].status == PlayerStatus.Playing)
            {
                turnSeat.Value = next;
                return;
            }
        }

        turnSeat.Value = -1;
        StartCoroutine(DealerTurn());
    }

    IEnumerator DealerTurn()
    {
        phase.Value = GamePhase.DealerTurn;

        // Buka kartu dealer yang ketutup
        for (int i = 0; i < cards.Count; i++)
            if (cards[i].seat == DEALER_SEAT && cards[i].id == HIDDEN_CARD)
                cards[i] = new TableCard { seat = DEALER_SEAT, id = dealerHiddenCard };
        yield return new WaitForSeconds(DEALER_DELAY);

        // Dealer cuma ambil kartu kalau masih ada player yang belum bust
        bool anyAlive = false;
        for (int i = 0; i < MAX_SEATS; i++)
            if (seats[i].bet > 0 && seats[i].status != PlayerStatus.Bust) anyAlive = true;

        while (anyAlive && GetScore(GetCards(DEALER_SEAT)) < DEALER_STOP)
        {
            AddCard(DEALER_SEAT, DrawCard());
            yield return new WaitForSeconds(DEALER_DELAY);
        }

        FinishRound();
    }

    void FinishRound()
    {
        int dealerScore = GetScore(GetCards(DEALER_SEAT));

        for (int i = 0; i < MAX_SEATS; i++)
        {
            SeatData seat = seats[i];
            if (seat.bet == 0) continue;

            int score = GetScore(GetCards(i));
            if (score > TARGET_SCORE) seat.status = PlayerStatus.Lose;
            else if (dealerScore > TARGET_SCORE || score > dealerScore) { seat.status = PlayerStatus.Win; seat.money += seat.bet * 2; }
            else if (score == dealerScore) { seat.status = PlayerStatus.Draw; seat.money += seat.bet; }
            else seat.status = PlayerStatus.Lose;

            seat.bet = 0;
            if (seat.nextBet > seat.money) seat.nextBet = Mathf.Max(BET_AMOUNT, seat.money);
            seats[i] = seat;
        }

        phase.Value = GamePhase.Result;
    }

    // DECK & SCORE

    void NewDeck()
    {
        deck.Clear();
        for (int i = 0; i < 52; i++) deck.Add(i);
        for (int i = deck.Count - 1; i > 0; i--)
        {
            int j = UnityEngine.Random.Range(0, i + 1);
            int temp = deck[i]; deck[i] = deck[j]; deck[j] = temp;
        }
    }

    int DrawCard()
    {
        if (deck.Count == 0) NewDeck();
        int card = deck[deck.Count - 1];
        deck.RemoveAt(deck.Count - 1);
        return card;
    }

    public static int GetValue(int cardId)
    {
        int rank = cardId % 13;
        if (rank == 0) return 11;
        if (rank >= 9) return 10;
        return rank + 1;
    }

    public static int GetScore(List<int> cardList)
    {
        int total = 0, aceCount = 0;
        foreach (int card in cardList)
        {
            if (card == HIDDEN_CARD) continue;
            total += GetValue(card);
            if (card % 13 == 0) aceCount++;
        }
        while (total > TARGET_SCORE && aceCount > 0) { total -= 10; aceCount--; }
        return total;
    }

    public static string GetSpriteName(int cardId)
    {
        if (cardId == HIDDEN_CARD) return "back_dark";
        return SUITS[cardId / 13] + "_" + RANKS[cardId % 13];
    }

    // Cari IP LAN laptop ini (yang 192.168.x.x diutamakan)
    static string GetLocalIp()
    {
        string fallback = "127.0.0.1";
        foreach (IPAddress ip in Dns.GetHostEntry(Dns.GetHostName()).AddressList)
        {
            if (ip.AddressFamily != AddressFamily.InterNetwork) continue;
            if (ip.ToString().StartsWith("192.168.")) return ip.ToString();
            if (fallback == "127.0.0.1") fallback = ip.ToString();
        }
        return fallback;
    }
}

public enum GamePhase { Waiting, PlayerTurn, DealerTurn, Result }
public enum PlayerStatus { Waiting, Playing, Stand, Bust, Blackjack, Win, Lose, Draw }
