using System;
using System.Collections.Generic;
using System.Linq;
using Network.Client;
using Scellecs.Morpeh;
using Unity.IL2CPP.CompilerServices;
using UnityEngine;
using VContainer;

[Il2CppSetOption(Option.NullChecks, false)]
[Il2CppSetOption(Option.ArrayBoundsChecks, false)]
[Il2CppSetOption(Option.DivideByZeroChecks, false)]
public sealed class BotEvaluatorSystem : ISystem
{
    [Inject] private NetworkMessageService _networkMessageService;
    [Inject] private FieldService _fieldService;
    [Inject] private BoardConfig _boardConfig;

    public World World { get; set; }

    private Filter _botFilter;
    private Filter _botTurnStateFilter;
    private Filter _tileFilter;

    private Stash<BotComponent> _botStash;
    private Stash<PlayerSideComponent> _sideStash;
    private Stash<LinkedPieceComponent> _linkedPieceStash;
    private Stash<LinkedTileComponent> _linkedTileStash;
    private Stash<TileComponent> _tileStash;
    private Stash<PieceComponent> _pieceStash;
    private Stash<BotTurnStateComponent> _botTurnStateStash;
    private Stash<AttackSchemeComponent> _attackSchemeStash;
    private Stash<LinkedObstacleComponent> _linkedObstacleStash;

    [Inject]
    private BotContext _botContext;

    [Inject]
    private BotEvaluatorConfig _config;

    public void OnAwake()
    {
        _botFilter = World.Filter.With<BotComponent>().Build();
        _botTurnStateFilter = World.Filter.With<BotTurnStateComponent>().Build();
        _tileFilter = World.Filter.With<TileComponent> ().With<TileMonoComponent> ().Build ();

        _botStash = World.GetStash<BotComponent>();
        _sideStash = World.GetStash<PlayerSideComponent>();
        _linkedPieceStash = World.GetStash<LinkedPieceComponent> ();
        _linkedTileStash = World.GetStash<LinkedTileComponent>();
        _tileStash = World.GetStash<TileComponent>();
        _pieceStash = World.GetStash<PieceComponent>();
        _botTurnStateStash = World.GetStash<BotTurnStateComponent>();
        _attackSchemeStash = World.GetStash<AttackSchemeComponent> ();
        _linkedObstacleStash = World.GetStash<LinkedObstacleComponent>();
    }

    public void OnUpdate(float deltaTime)
    {
        var bodTurnStateEntity = _botTurnStateFilter.First();
        ref var botTurnStateComponent = ref _botTurnStateStash.Get(bodTurnStateEntity);
        if (botTurnStateComponent.State != BotTurnState.Evaluating)
        {
            return;
        }

        var botEntity = _botFilter.First();
        ref var bot = ref _botStash.Get(botEntity);

        for (var i = 0; i < _botContext.RawActions.Count; i++)
        {
            var action = _botContext.RawActions[i];
            action.Score = Evaluate(action, bot.side);
            _botContext.RawActions[i] = action;
        }

        botTurnStateComponent.State = BotTurnState.MakeMove;
    }

    public void Dispose() { }

    private int Evaluate(BotAction action, PlayerSide botSide)
    {
        return action.Type switch
        {
            BotActionType.Move => EvaluateMove(action, botSide),
            BotActionType.Attack => EvaluateAttack(action, botSide),
            BotActionType.UpgradeMove => EvaluateUpgrade(action, botSide),
            BotActionType.Downgrade => 0,
            BotActionType.Add => EvaluateAdd(action, botSide),
            BotActionType.Remove => 0,
            BotActionType.RankUp => EvaluateRankUp(action, botSide),
            BotActionType.RankDown => EvaluateRankDown(action, botSide),
            BotActionType.RankDownEnemy => EvaluateRankDownEnemy(action, botSide),
            _ => throw new ArgumentOutOfRangeException()
        };
    }

    private int EvaluateAttack(BotAction action, PlayerSide botSide)
    {
        var score = 0;
        var pieceEntity = action.Piece;
        var pieceType = _pieceStash.Get(pieceEntity).Type;
        var pieceConfig = _config.PieceEvaluations.Find(x => x.Type == pieceType);
        var pieceLinkedTile = _linkedTileStash.Get(pieceEntity).Value;
        var targetTileEntity = action.TargetTile;

        if (_botContext.EnemyCanAttackTiles.Contains(pieceLinkedTile))
        {
            score += pieceConfig.EscapeGain;
        }
        if (_botContext.EnemyDefendedTiles.Contains(targetTileEntity))
        {
            score -= pieceConfig.ExposurePenalty;
        }

        var enemyPieceEntity = _linkedPieceStash.Get(targetTileEntity).Value;
        var enemyPieceType = _pieceStash.Get(enemyPieceEntity).Type;
        var enemyPieceConfig = _config.PieceEvaluations.Find(x => x.Type == enemyPieceType);
        score += enemyPieceConfig.KillGain;

        return score;
    }

    private int EvaluateMove(BotAction action, PlayerSide botSide)
    {
        var score = 0;
        var pieceEntity = action.Piece;
        var pieceType = _pieceStash.Get(pieceEntity).Type;
        var pieceConfig = _config.PieceEvaluations.Find(x => x.Type == pieceType);
        var pieceLinkedTile = _linkedTileStash.Get(pieceEntity).Value;

        var targetTileEntity = action.TargetTile;

        score += pieceConfig.Move;

        if (_botContext.EnemyCanAttackTiles.Contains(pieceLinkedTile))
        {
            score += pieceConfig.EscapeGain;
        }

        if (_botContext.EnemyDefendedTiles.Contains(targetTileEntity))
        {
            score -= pieceConfig.ExposurePenalty;
        }

        var scoreForThreatPiece = GetThreatScore(action.TargetTile, botSide, _attackSchemeStash.Get(action.Piece).Value);
        if (scoreForThreatPiece > 0)
        {
            score += scoreForThreatPiece;
        }

        return score;
    }

    private int EvaluateAdd(BotAction action, PlayerSide botSide)
    {
        var score = _config.AddPieceScore;

        var targetTileEntity = action.TargetTile;

        if (_botContext.EnemyDefendedTiles.Contains(targetTileEntity))
        {
            score -= _config.AddPieceScore;
        }

        return score;
    }

    private int EvaluateUpgrade(BotAction action, PlayerSide botSide)
    {
        var score = 0;
        var pieceEntity = action.Piece;
        var pieceType = _pieceStash.Get(pieceEntity).Type;
        var pieceConfig = _config.PieceEvaluations.Find(x => x.Type == pieceType);
        var pieceLinkedTile = _linkedTileStash.Get(pieceEntity).Value;

        var targetTileEntity = action.TargetTile;

        score += pieceConfig.UpgradeGain;

        if (_botContext.EnemyCanAttackTiles.Contains(pieceLinkedTile))
        {
            score += pieceConfig.EscapeGain;
        }

        if (_botContext.EnemyDefendedTiles.Contains(targetTileEntity))
        {
            score -= pieceConfig.ExposurePenalty;
        }

        return score;
    }

    private int EvaluateRankUp(BotAction action, PlayerSide botSide)
    {
        var score = 0;
        var pieceEntity = action.Piece;
        var pieceType = _pieceStash.Get(pieceEntity).Type;
        if (pieceType == PieceType.Circle)
        {
            return 0;
        }
        var pieceConfig = _config.PieceEvaluations.Find(x => x.Type == pieceType);

        var targetTileEntity = action.TargetTile;

        score += pieceConfig.RankUpGain;

        if (_botContext.EnemyDefendedTiles.Contains(targetTileEntity))
        {
            score -= pieceConfig.ExposurePenalty;
        }

        var oldScoreForThreat = GetThreatScore(action.TargetTile, botSide, _attackSchemeStash.Get(action.Piece).Value);

        var nextRank = pieceType == PieceType.Triangle ? PieceType.Square : PieceType.Circle;
        var nextRankAttackScheme = _boardConfig.AttackPieceSchemes
            .FirstOrDefault(x => x.Type == nextRank)?.AttackVectors;
        if (nextRankAttackScheme == null)
        {
            return score;
        }
        var nextScoreForThreat = GetThreatScore(action.TargetTile, botSide, nextRankAttackScheme);
        score += nextScoreForThreat - oldScoreForThreat;

        return score;
    }

    private int EvaluateRankDown(BotAction action, PlayerSide botSide)
    {
        var score = 0;
        var pieceEntity = action.Piece;
        var pieceType = _pieceStash.Get(pieceEntity).Type;
        if (pieceType == PieceType.Triangle)
        {
            return 0;
        }
        var pieceConfig = _config.PieceEvaluations.Find(x => x.Type == pieceType);

        var targetTileEntity = action.TargetTile;

        score -= pieceConfig.RankDownPenalty;

        // Если фигура под атакой врага - нам выгоднее ухудшить её
        if (_botContext.EnemyDefendedTiles.Contains(targetTileEntity))
        {
            score += pieceConfig.ExposurePenalty;
        }

        var oldScoreForThreat = GetThreatScore(action.TargetTile, botSide, _attackSchemeStash.Get(action.Piece).Value);

        var nextRank = pieceType == PieceType.Circle ? PieceType.Square : PieceType.Triangle;
        var nextRankAttackScheme = _boardConfig.AttackPieceSchemes
            .FirstOrDefault(x => x.Type == nextRank)?.AttackVectors;
        if (nextRankAttackScheme == null)
        {
            return score;
        }
        var nextScoreForThreat = GetThreatScore(action.TargetTile, botSide, nextRankAttackScheme);
        score += nextScoreForThreat - oldScoreForThreat;

        return score;
    }

    private int EvaluateRankDownEnemy(BotAction action, PlayerSide botSide)
    {
        var side = botSide == PlayerSide.Red ? PlayerSide.Black : PlayerSide.Red;
        return -EvaluateRankDown(action, side);
    }

    private int GetThreatScore(Entity targetTileEntity, PlayerSide botSide, List<PieceVector> attackSchemeComponent)
    {
        var targetTileId = _tileStash.Get(targetTileEntity).Id;
        var blockingMoveTiles = new List<int> ();
        foreach (var tileEntity in _tileFilter)
        {
            //Здесь можно менять правила обхода препятствий по тегам на тайлах от карт кармы
            if (_linkedObstacleStash.Has (tileEntity))
            {
                blockingMoveTiles.Add (_tileStash.Get (tileEntity).Id);
            }

            if (_linkedPieceStash.Has (tileEntity))
            {
                blockingMoveTiles.Add(_tileStash.Get(tileEntity).Id);
            }
        }
        var newTilesUnderAttack = _fieldService.GetTilesByScheme(
            botSide,
            attackSchemeComponent,
            targetTileId, blockingMoveTiles, true);


        var scoreForThreatPiece = 0;
        foreach (var tileEntity in _tileFilter)
        {
            var tileId = _tileStash.Get (tileEntity).Id;
            if (!newTilesUnderAttack.Contains(tileId))
            {
                continue;
            }

            if (!_linkedPieceStash.Has(tileEntity))
            {
                continue;
            }
            var linkedPieceEntity = _linkedPieceStash.Get(tileEntity).Value;
            if (!IsEnemyPiece(linkedPieceEntity))
            {
                continue;
            }

            var linkedPieceType = _pieceStash.Get(linkedPieceEntity).Type;
            var linkedPieceConfig = _config.PieceEvaluations.Find(x => x.Type == linkedPieceType);
            if (scoreForThreatPiece < linkedPieceConfig.ThreatGain)
            {
                scoreForThreatPiece = linkedPieceConfig.ThreatGain;
            }
        }

        return scoreForThreatPiece;
    }

    private bool IsEnemyPiece(Entity pieceEntity)
    {
        ref var bot = ref _botStash.Get(_botFilter.First());
        ref var side = ref _sideStash.Get(pieceEntity);
        return side.side != bot.side;
    }
}

