using Scellecs.Morpeh;
using Unity.IL2CPP.CompilerServices;
using VContainer;

[Il2CppSetOption(Option.NullChecks, false)]
[Il2CppSetOption(Option.ArrayBoundsChecks, false)]
[Il2CppSetOption(Option.DivideByZeroChecks, false)]
public sealed class BotTurnTrackingSystem : ISystem
{
    [Inject] private readonly BotConfig _botConfig;
    [Inject] private readonly BotUiService _botUiService;

    public World World { get; set; }

    private Filter _botFilter;
    private Filter _matchStateFilter;
    private Filter _botTurnStateFilter;
    private Filter _botDelayFilter;

    private Stash<BotComponent> _botStash;
    private Stash<MatchStateComponent> _matchStateStash;
    private Stash<BotTurnStateComponent> _botTurnStateStash;
    private Stash<BotFirstTurnComponent> _botFirstTurnStash;
    private Stash<BotDelayComponent> _botDelayStash;
    private Stash<PlayOpponentsCardComponent> _playOpponentsCardStash;

    public void OnAwake()
    {
        _botFilter = World.Filter
            .With<BotComponent>()
            .Build();

        _matchStateFilter = World.Filter
            .With<MatchStateComponent>()
            .Build();

        _botTurnStateFilter = World.Filter
            .With<BotTurnStateComponent>()
            .Build();

        _botDelayFilter = World.Filter
            .With<BotDelayComponent>()
            .Build();

        _botStash = World.GetStash<BotComponent>();
        _matchStateStash = World.GetStash<MatchStateComponent>();
        _botTurnStateStash = World.GetStash<BotTurnStateComponent>();
        _botFirstTurnStash = World.GetStash<BotFirstTurnComponent>();
        _botDelayStash = World.GetStash<BotDelayComponent>();
        _playOpponentsCardStash = World.GetStash<PlayOpponentsCardComponent>();
    }

    public void OnUpdate(float deltaTime)
    {
        var bodTurnStateEntity = _botTurnStateFilter.First();
        ref var botTurnStateComponent = ref _botTurnStateStash.Get(bodTurnStateEntity);
        if (botTurnStateComponent.State != BotTurnState.AwaitingTurn)
        {
            return;
        }

        ref var matchStateComponent = ref _matchStateStash.Get(_matchStateFilter.First());

        var botEntity = _botFilter.First();
        ref var bot = ref _botStash.Get(botEntity);

        if (botTurnStateComponent.TurnDelayCountdown > 0)
        {
            botTurnStateComponent.TurnDelayCountdown -= deltaTime;
            return;
        }

        var isBotTurn = (bot.side == PlayerSide.Red && matchStateComponent.state == MatchState.TurnRed)
            || (bot.side == PlayerSide.Black && matchStateComponent.state == MatchState.TurnBlack);

        _botUiService.IsTurnBot = isBotTurn;

        if (isBotTurn)
        {
            if (_playOpponentsCardStash.Has(botEntity))
            {
                botTurnStateComponent.State = BotTurnState.PlayOpponentsCard;
                return;
            }
            if (_botFirstTurnStash.Has(botEntity))
            {
                MakeDelayedTransition(bodTurnStateEntity, BotTurnState.TryPlayCard, _botConfig.FirstTurnDelayCountdown);
                _botFirstTurnStash.Remove(botEntity);
            }
            else
            {
                botTurnStateComponent.State = BotTurnState.TryPlayCard;
            }
        }
        else
        {
            if (!_botFirstTurnStash.Has(botEntity))
            {
                _botFirstTurnStash.Add(botEntity);
            }
        }
    }

    public void Dispose() { }


    private void MakeDelayedTransition(Entity botTurnStateEntity, BotTurnState nextState, float delay)
    {
        if (delay == 0)
        {
            _botTurnStateStash.Get(botTurnStateEntity).State = nextState;
            return;
        }

        var botDelayEntity = _botDelayFilter.First();
        ref var botDelayComponent = ref _botDelayStash.Get(botDelayEntity);
        botDelayComponent.NextState = nextState;
        botDelayComponent.Delay = delay;

        ref var botTurnStateComponent = ref _botTurnStateStash.Get(botTurnStateEntity);
        botTurnStateComponent.State = BotTurnState.Delay;
    }
}
