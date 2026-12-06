namespace RfgMountTest;

/// <summary>
/// Weapons Mason carries in his hands rather than among his weapons, those with the flag non-inventory: the propane tank (player_pickup_non_inventory,
/// 0xAC2720). He takes it up with its "equip" (its group's 2hpckup) and it is in his hands from its "impact start"; he throws it as anything thrown, and is
/// given back the weapon he had. The use key, or taking another weapon, sets it down (player_set_down_non_inventory, 0xABE780): still picking it up he lets
/// go of it at once, 0.3 m ahead of where it lay; with it in his hands he puts it down with its "unequip" (2hdrop). Then he takes the weapon he had.
/// </summary>
public sealed partial class PlayerWeapons
{
	/// <summary>What he carries in his hands: not one of his slots.</summary>
	public Slot Carried { get; private set; }
	public bool Carrying => Carried is not null;

	LooseWeapons.Loose _carrying;
	Slot _before, _after;
	AnimationMixer.Acting _settingDown;
	bool _setting, _taken;

	/// <summary>Takes one up in his hands, the weapon in hand going away.</summary>
	public void PickUp( LooseWeapons.Loose loose )
	{
		if ( Carrying || Striking || Throwing || _away ) return;
		_before = Current;
		_after = null;
		_carrying = loose;
		_taken = _setting = false;
		Carried = new Slot { Data = loose.Weapon, Model = new HeldWeapon( GameObject, loose.Weapon ), Magazine = 1 };
		Equip( Carried );
	}

	/// <summary>Sets down what he carries, then takes a weapon: the one asked for, else the one he had. Not while he strikes or throws with it.</summary>
	public void SetDown( Slot then = null )
	{
		if ( !Carrying ) return;
		_after = then ?? _after;
		if ( _setting || Striking || Throwing ) return;
		if ( !_taken )
		{
			// Still picking it up: he lets go at once, and it moves 0.3 m his way ahead (0xABE7E3, 0x3FD33333…)
			_mixed.Mixer.Stop( _equip );
			_equip = null;
			if ( _carrying.Made.IsValid() ) _carrying.Made.WorldPosition += WorldRotation.Forward * 0.3f * M;
			Finish();
			return;
		}
		_setting = true;
		_settingDown = _set?.Action( "unequip" ) is not null ? _mixed.Mixer.Do( "unequip", AnimationMixer.HighestLevel ) : null;
		if ( _settingDown is null ) PutDown();
	}

	/// <summary>Once a frame: it is in his hands once its model shows; it is down once "unequip" ends.</summary>
	void KeepCarrying()
	{
		if ( !Carrying ) return;
		if ( !_taken && Current == Carried && Carried.Model.Visible )
		{
			_taken = true;
			LooseWeapons.Taken( _carrying );
		}
		if ( !_setting ) return;
		// He lets go of it at its "impact start" if it has one, else at its end
		float lets = _settingDown?.Notes.TimeOf( "impact start" ) ?? -1;
		if ( !_mixed.Mixer.IsDoing( _settingDown ) || lets >= 0 && _settingDown.Time >= lets ) PutDown();
	}

	/// <summary>It is let go of where it is in his hands, to settle from there. Without its model, below his hand at his feet (Ours).</summary>
	void PutDown()
	{
		var place = Carried.Model.Where ?? new Transform( ThrowingHand.WithZ( WorldPosition.z + 0.05f * M ), Rotation.FromYaw( WorldRotation.Yaw() ) );
		Scene.GetSystem<LooseWeapons>()?.SetDown( _carrying, place );
		Finish();
	}

	/// <summary>It leaves his hands as itself (LooseWeapons.Toss), and what he held of it is gone.</summary>
	/// <param name="velocity">In metres a second.</param>
	void Toss( Vector3 from, Vector3 velocity )
	{
		Carried.Model.Visible = false;
		Carried.Model.Hide();
		var turn = Rotation.FromYaw( WorldRotation.Yaw() );
		var spin = Current.Data.Values.Number( "projectile_info/angular_velocity/x" );
		Scene.GetSystem<LooseWeapons>()?.Toss( _carrying, new Transform( from, turn ), velocity * M, turn.Right * spin );
	}

	/// <summary>Thrown: he takes the weapon he had.</summary>
	void Thrown() => Finish();

	/// <summary>He has it no more: he takes the weapon asked for, else the one he had, else his first.</summary>
	void Finish()
	{
		var carried = Carried;
		Carried = null;
		_carrying = null;
		_setting = _taken = false;
		_settingDown = null;
		var next = _after is not null && Slots.Contains( _after ) ? _after : _before is not null && Slots.Contains( _before ) ? _before : Slots.FirstOrDefault();
		_before = _after = null;
		if ( next is not null ) Equip( next );
		else
		{
			_mixed.Mixer.Stop( _equip );
			_equip = null;
			_pending = false;
			Current = null;
		}
		carried.Model.Destroy();
	}

	/// <summary>Put away, as he gets in a vehicle: Ours, he lets go of it at once where he is.</summary>
	void LetGo()
	{
		if ( !Carrying ) return;
		if ( _taken ) PutDown();
		else Finish();
	}
}
