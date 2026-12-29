using Meitou.Simulation;
using Meitou.Simulation.Network;

namespace TitansOfKenshiMeitou;

public enum TitanDo : byte
{
    /// <summary>The characters aim at the target's part <see cref="TitanCommand.Value"/> of <see cref="Titans.Parts"/> (-1: anywhere).</summary>
    Aim,
    /// <summary><see cref="Aim"/>, and attack the target: with the turret for a gunner on one, else on foot.</summary>
    Attack,
    /// <summary>The target falls now; <see cref="TitanCommand.Value"/>: the legs that count as broken from here, as bits (-1: no more than before). Only another mod asks for it.</summary>
    Fall,
    /// <summary>The target heals and lies down as a hill, on flat ground no farther off than <see cref="TitanCommand.Value"/>. For the test starts.</summary>
    Bury,
    /// <summary>The target is awake at once, without coming out of the ground. For the test starts.</summary>
    Wake,
}

/// <summary>What the mod's rows ask of the world.</summary>
public sealed record TitanCommand(TitanDo Do, IReadOnlyList<CharacterId> Who, CharacterId Target, int Value) : SimCommand;

sealed class TitanCommandCodec : ICommandCodec<TitanCommand>
{
    public void Write(BinaryWriter writer, TitanCommand command)
    {
        writer.Write((byte)command.Do);
        writer.Write(command.Who.Count);
        foreach (var id in command.Who) Write(writer, id);
        Write(writer, command.Target);
        writer.Write(command.Value);
    }

    public TitanCommand Read(BinaryReader reader, long tick)
    {
        var what = (TitanDo)reader.ReadByte();
        int count = reader.ReadInt32();
        if (count is < 0 or > 1024) throw new InvalidDataException("too many characters");
        var who = new CharacterId[count];
        for (int i = 0; i < count; i++) who[i] = ReadId(reader);
        return new TitanCommand(what, who, ReadId(reader), reader.ReadInt32()) { Tick = tick };
    }

    static void Write(BinaryWriter writer, CharacterId id)
    {
        writer.Write(id.Slot);
        writer.Write(id.Generation);
    }

    static CharacterId ReadId(BinaryReader reader) => new(reader.ReadInt32(), reader.ReadInt32());
}
