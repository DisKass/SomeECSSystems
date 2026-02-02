using System;
using System.Collections.Generic;
using Network.Client;
using Scellecs.Morpeh;
using Unity.IL2CPP.CompilerServices;
using VContainer;

[Il2CppSetOption(Option.NullChecks, false)]
[Il2CppSetOption(Option.ArrayBoundsChecks, false)]
[Il2CppSetOption(Option.DivideByZeroChecks, false)]
public sealed class ProtectionBarrierCardSystem : ISystem
{
    [Inject] private NetworkMessageService _networkMessageService;
    [Inject] private ActionPointsConfig _actionPointsConfig;

    public World World { get; set; }

    private Stash<KarmaCardComponent> _karmaCardStash;
    private Stash<PlayerSideComponent> _playerSideStash;
    private Stash<ProtectionBarrierCardComponent> _protectionBarrierCardStash;
    private Stash<TurnStateComponent> _turnStateStash;
    private Stash<LinkedPieceComponent> _linkedPieceStash;
    private Stash<TileComponent> _tileStash;
    private Stash<LinkedObstacleComponent> _linkedObstacleStash;
    private Stash<TileMonoComponent> _tileMonoStash;
    private Stash<ProtectionBarrierTileForObstacle> _tileForObstacleStash;
    private Stash<BlockPieceSelectTag> _blockPieceSelectStash;

    private Event<PickCardEvent> _pickCardEvent;
    private Event<DiscardCardEvent> _discardCardEvent;
    private Event<PlayCardEvent> _playCardEvent;
    private Event<TileClickEvent> _clickEvent;

    private Filter _playerFilter;
    private Filter _cardOwnerFilter;
    private Filter _turnStateFilter;
    private Filter _tileFilter;

    public void OnAwake() {
        _karmaCardStash = World.GetStash<KarmaCardComponent>();
        _playerSideStash = World.GetStash<PlayerSideComponent>();
        _protectionBarrierCardStash = World.GetStash<ProtectionBarrierCardComponent>();
        _turnStateStash = World.GetStash<TurnStateComponent>();
        _linkedPieceStash = World.GetStash<LinkedPieceComponent>();
        _tileStash = World.GetStash<TileComponent>();
        _linkedObstacleStash = World.GetStash<LinkedObstacleComponent>();
        _tileMonoStash = World.GetStash<TileMonoComponent>();
        _tileForObstacleStash = World.GetStash<ProtectionBarrierTileForObstacle>();
        _blockPieceSelectStash = World.GetStash<BlockPieceSelectTag>();

        _pickCardEvent = World.GetEvent<PickCardEvent>();
        _discardCardEvent = World.GetEvent<DiscardCardEvent>();
        _playCardEvent = World.GetEvent<PlayCardEvent>();
        _clickEvent = World.GetEvent<TileClickEvent>();

        _playerFilter = World.Filter.With<LocalPlayerTag>().With<KarmaCardComponent>().Build();
        _cardOwnerFilter = World.Filter.With<LocalPlayerTag>().With<ProtectionBarrierCardComponent>().Build();
        _turnStateFilter = World.Filter.With<TurnStateComponent>().Build();
        _tileFilter = World.Filter.With<TileComponent>().Build();
    }

    public void OnUpdate(float deltaTime) {
        HandlePickCardEvent();

        UpdateCardMetadata();

        foreach (var playerEntity in _cardOwnerFilter)
        {
            if (!_karmaCardStash.Has(playerEntity))
            {
                return;
            }
        }

        HandlePlayCardEvent();

        UpdateCard();
    }

    public void Dispose() { }

    /// <summary>
    /// Действие карты при её вытягивании из колоды
    /// </summary>
    private void HandlePickCardEvent()
    {
        foreach (var evt in _pickCardEvent.publishedChanges)
        {
            foreach (var playerEntity in _playerFilter)
            {
                if (_playerSideStash.Get(playerEntity).side != evt.Side)
                {
                    continue;
                }

                if (_karmaCardStash.Get(playerEntity).CardType != KarmaCardType.ProtectionBarrier)
                {
                    continue;
                }

                _protectionBarrierCardStash.Add(playerEntity, new ProtectionBarrierCardComponent() { State = ProtectionBarrierStates.None });
            }
        }
    }

    /// <summary>
    /// Обновление метаданных карты. Время использования, сброс. Прекращение действия из-за внешних систем
    /// </summary>
    private void UpdateCardMetadata()
    {
        foreach (var playerEntity in _cardOwnerFilter)
        {
            ref var turnStateComponent = ref _turnStateStash.Get(_turnStateFilter.First());
            // Карта кармы была сброшена игроком, специфический компонент карты можно убрать
            // и закончить обрабатывать ее логику
            if (!_karmaCardStash.Has(playerEntity))
            {
                CancelEffect(playerEntity);
                _protectionBarrierCardStash.Remove(playerEntity);
                return;
            }
            ref var cardComponent = ref _karmaCardStash.Get(playerEntity);

            // Проверка возможности разыграть карту только в начале хода игрока.
            if (_playerSideStash.Get(playerEntity).side == turnStateComponent.lastPlayer)
            {
                cardComponent.CanPlay = !cardComponent.IsPlayed
                                        && turnStateComponent.movePoints == _actionPointsConfig.movePoints;
            }

            // Убираем компонент и его эффект при сбросе карты (в конце периода кармы)
            foreach (var evt in _discardCardEvent.publishedChanges)
            {
                if (evt.Side != _playerSideStash.Get(playerEntity).side)
                {
                    continue;
                }
                CancelEffect(playerEntity);
                _protectionBarrierCardStash.Remove(playerEntity);
            }
        }
    }

    /// <summary>
    /// Применение эффектов при разыгрывании карты
    /// </summary>
    private void HandlePlayCardEvent()
    {
        foreach (var evt in _playCardEvent.publishedChanges)
        {
            foreach (var playerEntity in _playerFilter)
            {
                if (_playerSideStash.Get(playerEntity).side != evt.Side)
                {
                    continue;
                }
                if (_karmaCardStash.Get(playerEntity).CardType != KarmaCardType.ProtectionBarrier)
                {
                    continue;
                }
                ApplyInitialEffect(playerEntity);
            }
        }
    }

    /// <summary>
    /// Применение начального эффекта
    /// </summary>
    /// <param name="playerEntity"></param>
    private void ApplyInitialEffect(Entity playerEntity)
    {
        _blockPieceSelectStash.Add(playerEntity);
        ref var protectionBarrier = ref _protectionBarrierCardStash.Get(playerEntity);
        protectionBarrier.State = ProtectionBarrierStates.HighlightTilesFirst;
    }

    /// <summary>
    /// Подсвечиваем поле для первого выбора тайла
    /// </summary>
    private void HighlightTilesForFirstSelection()
    {
        var emptyTiles = new HashSet<int>();
        foreach (var tileEntity in _tileFilter)
        {
            if (_linkedPieceStash.Has(tileEntity))
            {
                continue;
            }

            if (_linkedObstacleStash.Has(tileEntity))
            {
                continue;
            }

            emptyTiles.Add(_tileStash.Get(tileEntity).Id);
        }
        const int width = 12;

        var tilesWithEmptySide = new HashSet<int>();

        foreach (var id in emptyTiles)
        {
            var hasLeft  = id % width != 0   && emptyTiles.Contains(id - 1);
            var hasRight = id % width != (width - 1) && emptyTiles.Contains(id + 1);

            if (hasLeft || hasRight)
            {
                tilesWithEmptySide.Add(id);
            }
        }

        foreach (var tileEntity in _tileFilter)
        {
            ref var tile = ref _tileStash.Get(tileEntity);
            if (tilesWithEmptySide.Contains(tile.Id))
            {
                _tileForObstacleStash.Add(tileEntity, new ProtectionBarrierTileForObstacle());
                _tileMonoStash.Get(tileEntity).Value
                    .SetVisualState(TileVisualGroup.Player, TileVisualLayer.Selected);
            }
            else
            {
                _tileMonoStash.Get(tileEntity).Value
                    .SetVisualState(TileVisualGroup.Common, TileVisualLayer.Hided);
            }
        }

    }

    /// <summary>
    /// Подсвечиваем поле для второго выбора тайла
    /// </summary>
    private void HighlightTilesForSecondSelection(Entity playerEntity)
    {
        ref var protectionBarrier = ref _protectionBarrierCardStash.Get(playerEntity);
        const int width = 12;
        foreach (var tileEntity in _tileFilter)
        {
            ref var tile = ref _tileStash.Get(tileEntity);

            var hasLeft  = tile.Id % width != 0  && tile.Id-1 == protectionBarrier.FirstTileIndex;
            var hasRight = tile.Id % width != (width - 1) && tile.Id+1 == protectionBarrier.FirstTileIndex;

            if (_linkedPieceStash.Has(tileEntity) || _linkedObstacleStash.Has(tileEntity))
            {
                HideTile(tileEntity);
                continue;
            }

            if (hasLeft || hasRight)
            {
                _tileForObstacleStash.Add(tileEntity, new ProtectionBarrierTileForObstacle());
                _tileMonoStash.Get(tileEntity).Value
                    .SetVisualState(TileVisualGroup.Player, TileVisualLayer.Selected);
            }
            else
            {
                HideTile(tileEntity);
            }
        }
    }

    private void HideTile(Entity tileEntity)
    {
        _tileMonoStash.Get(tileEntity).Value
            .SetVisualState(TileVisualGroup.Common, TileVisualLayer.Hided);
    }

    /// <summary>
    /// Логика карты кармы
    /// </summary>
    private void UpdateCard()
    {
        foreach (var playerEntity in _cardOwnerFilter)
        {
            ref var turnStateComponent = ref _turnStateStash.Get(_turnStateFilter.First());
            ref var playerSideComponent = ref _playerSideStash.Get(playerEntity);
            if (turnStateComponent.lastPlayer != playerSideComponent.side)
            {
                continue;
            }

            ref var protectionBarrier = ref _protectionBarrierCardStash.Get(playerEntity);
            switch (protectionBarrier.State)
            {
                case ProtectionBarrierStates.None:
                    break;
                case ProtectionBarrierStates.HighlightTilesFirst:
                    HighlightTilesForFirstSelection();
                    protectionBarrier.State = ProtectionBarrierStates.SelectFirstTile;
                    break;
                case ProtectionBarrierStates.SelectFirstTile:
                    HandleClick(playerEntity);
                    break;
                case ProtectionBarrierStates.HighlightTilesSecond:
                    HighlightTilesForSecondSelection(playerEntity);
                    protectionBarrier.State = ProtectionBarrierStates.SelectSecondTile;
                    break;
                case ProtectionBarrierStates.SelectSecondTile:
                    HandleClick(playerEntity);
                    break;
                case ProtectionBarrierStates.Reset:
                    _blockPieceSelectStash.Remove(playerEntity);
                    protectionBarrier.State = ProtectionBarrierStates.None;
                    break;
                default:
                    throw new ArgumentOutOfRangeException();
            }
        }
    }


    /// <summary>
    /// Ловим клики игрока
    /// </summary>
    /// <param name="playerEntity"></param>
    private void HandleClick(Entity playerEntity)
    {
        ref var protectionBarrier = ref _protectionBarrierCardStash.Get(playerEntity);

        foreach (var evt in _clickEvent.publishedChanges)
        {
            var targetTileEntity = evt.TargetTile;

            if (!_tileForObstacleStash.Has(targetTileEntity))
            {
                continue;
            }

            ref var tile = ref _tileStash.Get(targetTileEntity);

            _networkMessageService.BroadcastMessage(new SpawnObstacleNetworkMessage()
            {
                TileId = tile.Id
            });

            if (protectionBarrier.State == ProtectionBarrierStates.SelectFirstTile)
            {
                protectionBarrier.FirstTileIndex = tile.Id;
                protectionBarrier.State = ProtectionBarrierStates.HighlightTilesSecond;
            }
            else
            {
                protectionBarrier.SecondTileIndex = tile.Id;
                protectionBarrier.State = ProtectionBarrierStates.Reset;
            }
            ResetField();
        }
    }

    /// <summary>
    /// Сбрасываем действие карты
    /// </summary>
    /// <param name="playerEntity"></param>
    private void CancelEffect(Entity playerEntity)
    {
        ref var protectionBarrier = ref _protectionBarrierCardStash.Get(playerEntity);
        foreach (var tileEntity in _tileFilter)
        {
            ref var tile = ref _tileStash.Get(tileEntity);
            if (tile.Id == protectionBarrier.FirstTileIndex || tile.Id == protectionBarrier.SecondTileIndex)
            {
                _networkMessageService.BroadcastMessage(new RemoveObstacleNetworkMessage()
                {
                    TileId = tile.Id
                });
            }
        }
        _blockPieceSelectStash.Remove(playerEntity);
    }

    /// <summary>
    /// Восстанавливаем поле. Убираем выделения
    /// </summary>
    private void ResetField()
    {
        foreach (var tileEntity in _tileFilter)
        {
            if (_tileForObstacleStash.Has(tileEntity))
            {
                _tileMonoStash.Get(tileEntity).Value
                    .SetVisualState(TileVisualGroup.Player, TileVisualLayer.Default);
                _tileForObstacleStash.Remove(tileEntity);
            }
            else
            {
                _tileMonoStash.Get(tileEntity).Value
                    .SetVisualState(TileVisualGroup.Common, TileVisualLayer.Default);
            }
        }
    }
}

