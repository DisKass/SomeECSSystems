using System;
using System.Collections.Generic;
using System.Linq;
using Network.Client;
using Scellecs.Morpeh;
using Unity.IL2CPP.CompilerServices;
using VContainer;
using Random = UnityEngine.Random;

[Il2CppSetOption(Option.NullChecks, false)]
[Il2CppSetOption(Option.ArrayBoundsChecks, false)]
[Il2CppSetOption(Option.DivideByZeroChecks, false)]
public sealed class BotMakeMoveSystem : ISystem
{
    public World World { get; set; }

    private Filter _botTurnStateFilter;
    private Filter _turnStateFilter;

    private Stash<BotTurnStateComponent> _botTurnStateStash;
    private Stash<TurnStateComponent> _turnStateStash;
    private Stash<LinkedTileComponent> _linkedTileStash;
    private Stash<TileComponent> _tileStash;

    private Event<TurnEndBotEvent> _turnEndBotEvent;
    private Event<ClickToSpawnAreaEvent> _clickToSpawnAreaEvent;
    private Event<TileClickEvent> _clickEvent;

    [Inject] private NetworkMessageService _networkMessageService;
    [Inject] private BotContext _botContext;
    [Inject] private ActionPointsConfig _actionPointsConfig;

    public void OnAwake()
    {
        _botTurnStateFilter = World.Filter.With<BotTurnStateComponent>().Build();
        _turnStateFilter    = World.Filter.With<TurnStateComponent>().Build();

        _botTurnStateStash = World.GetStash<BotTurnStateComponent>();
        _turnStateStash    = World.GetStash<TurnStateComponent>();
        _linkedTileStash   = World.GetStash<LinkedTileComponent>();
        _tileStash         = World.GetStash<TileComponent>();

        _turnEndBotEvent       = World.GetEvent<TurnEndBotEvent>();
        _clickToSpawnAreaEvent = World.GetEvent<ClickToSpawnAreaEvent>();
        _clickEvent = World.GetEvent<TileClickEvent>();
    }

    public void OnUpdate(float deltaTime)
    {
        var botTurnEntity = _botTurnStateFilter.First();
        ref var botTurn = ref _botTurnStateStash.Get(botTurnEntity);

        if (botTurn.State != BotTurnState.MakeMove)
        {
            return;
        }

        ref var turnState = ref _turnStateStash.Get(_turnStateFilter.First());

        // сортировка по убыванию выгоды
        _botContext.RawActions.Sort((a, b) => b.Score.CompareTo(a.Score));

        if (TryGetRandomMax(a => a.Type
                is BotActionType.Add
                or BotActionType.RankUp
                or BotActionType.RankDown
                or BotActionType.RankDownEnemy, out var addAction))
        {
            MakeMove(addAction);
            FinishTurn(ref botTurn);
            return;
        }
        if (_botContext.RawActions.Count == 0)
        {
            _turnEndBotEvent.NextFrame(new TurnEndBotEvent());
            FinishTurn(ref botTurn);
            return;
        }

        var bestAction = _botContext.RawActions[0];

        bool forcedMove =
            bestAction.Score < 0 &&
            turnState.movePoints == _actionPointsConfig.movePoints &&
            turnState.attackPoints == _actionPointsConfig.attackPoints;

        if (forcedMove)
        {
            MakeMove(bestAction);
            FinishTurn(ref botTurn);
            return;
        }

        bool moveMade = false;

        bool shouldMove = turnState.movePoints > 1 || !HasAttackActions();

        if (shouldMove && TryGetRandomMax(a => a.Type != BotActionType.Attack, out var moveAction))
        {
            if (moveAction.Score >= 0)
            {
                MakeMove(moveAction);
                moveMade = true;
            }
        }

        if (!moveMade && turnState.attackPoints > 0 &&
            TryGetRandomMax(a => a.Type == BotActionType.Attack, out var attackAction))
        {
            if (attackAction.Score >= 0)
            {
                MakeMove(attackAction);
                moveMade = true;
            }
        }

        if (!moveMade)
        {
            _turnEndBotEvent.NextFrame(new TurnEndBotEvent());
        }

        FinishTurn(ref botTurn);
    }

    public void Dispose() { }

    private bool HasAttackActions() =>
        _botContext.RawActions.Any(a => a.Type == BotActionType.Attack);

    private bool TryGetRandomMax(Func<BotAction, bool> predicate, out BotAction result)
    {
        List<BotAction> filtered = null;

        foreach (var a in _botContext.RawActions)
        {
            if (predicate(a))
            {
                filtered ??= new List<BotAction>(8);
                filtered.Add(a);
            }
        }

        if (filtered == null || filtered.Count == 0)
        {
            result = default;
            return false;
        }

        int maxScore = filtered[0].Score;
        for (int i = 1; i < filtered.Count; i++)
        {
            if (filtered[i].Score > maxScore)
                maxScore = filtered[i].Score;
        }

        int bestCount = 0;
        for (int i = 0; i < filtered.Count; i++)
        {
            if (filtered[i].Score == maxScore)
                bestCount++;
        }

        int chosen = Random.Range(0, bestCount);
        int index = 0;

        for (int i = 0; i < filtered.Count; i++)
        {
            if (filtered[i].Score == maxScore)
            {
                if (index == chosen)
                {
                    result = filtered[i];
                    return true;
                }
                index++;
            }
        }

        result = default;
        return false;
    }

    private void FinishTurn(ref BotTurnStateComponent state)
    {
        state.State = BotTurnState.Reset;
    }

    private void MakeMove(BotAction action)
    {
        switch (action.Type) {
            case BotActionType.Move:
                Move(action);
                break;

            case BotActionType.Attack:
                Attack(action);
                break;

            case BotActionType.UpgradeMove:
                Move(action);
                break;

            case BotActionType.Downgrade:
                break;

            case BotActionType.RankUp:
                RankUp(action);
                break;
            case BotActionType.RankDown:
                RankDown(action);
                break;
            case BotActionType.RankDownEnemy:
                RankDown(action);
                break;

            case BotActionType.Add:
                Add(action);
                break;

            case BotActionType.Remove:
                break;
        }
    }

    private void Move(BotAction action)
    {
        var tile = _linkedTileStash.Get(action.Piece).Value;

        _networkMessageService.BroadcastMessage(new ItemMoveNetworkMessage {
            CurrentTileId = _tileStash.Get(tile).Id,
            TargetTileId = _tileStash.Get(action.TargetTile).Id
        });
    }

    private void Attack(BotAction action)
    {
        var tile = _linkedTileStash.Get(action.Piece).Value;

        _networkMessageService.BroadcastMessage(new ItemAttackNetworkMessage {
            CurrentTileId = _tileStash.Get(tile).Id,
            TargetTileId = _tileStash.Get(action.TargetTile).Id
        });
    }

    private void Add(BotAction action)
    {
        // TODO: Спавнить фигуру и обновлять кладбище
        _clickToSpawnAreaEvent.NextFrame(new ClickToSpawnAreaEvent {
            TileEntity = action.TargetTile
        });
    }

    private void RankUp(BotAction action)
    {
        _clickEvent.NextFrame(new TileClickEvent {
            TargetTile = action.TargetTile
        });
    }

    private void RankDown(BotAction action)
    {
        _clickEvent.NextFrame(new TileClickEvent {
            TargetTile = action.TargetTile
        });
    }
}
