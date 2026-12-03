using Sandbox.ModelEditor;
using Vec3 = System.Numerics.Vector3;

namespace GeoMod.Characters;

/// <summary>
/// How a piece of clothing on a model swings, for game code to move its bones by: the model's "rf_cloth" data, one a piece. Lengths are in inches and
/// s&amp;box's axes; bones are named as the model's are, and places are from them as they stand in the rest pose, where no bone is turned.
/// </summary>
[GameData( "rf_cloth", AllowMultiple = true )]
public class ClothData
{
	/// <summary>A point of the cloth.</summary>
	public class Node
	{
		/// <summary>The bone it moves; empty if it moves none.</summary>
		public string Bone { get; set; }
		/// <summary>The body's bone it would be still on, and where from it.</summary>
		public string Body { get; set; }
		public Vector3 Place { get; set; }
		/// <summary>The node it hangs from; -1 for one fixed to the body.</summary>
		public int Parent { get; set; }
		/// <summary>The link it hangs on, or -1.</summary>
		public int Link { get; set; }
		/// <summary>A bit for each capsule it is kept out of.</summary>
		public int Capsules { get; set; }
		public float Wind { get; set; }
	}

	public class Link
	{
		public int A { get; set; }
		public int B { get; set; }
		public int Capsules { get; set; }
		public float Length { get; set; }
		/// <summary>How far from its length, as a share of it, it can get before it is pulled straight back.</summary>
		public float Stretch { get; set; }
	}

	/// <summary>A part of the wearer the cloth is kept out of.</summary>
	public class Capsule
	{
		/// <summary>Empty: placed from the wearer itself.</summary>
		public string Bone { get; set; }
		public bool Rounded { get; set; }
		public float Radius { get; set; }
		public Vector3 From { get; set; }
		public Vector3 To { get; set; }
	}

	/// <summary>A bone that moves stiffly with a node's.</summary>
	public class Follower
	{
		public string Bone { get; set; }
		public int Node { get; set; }
		public Vector3 Place { get; set; }
	}

	/// <summary>The clothing's mesh.</summary>
	public string Name { get; set; }
	public int Passes { get; set; }
	/// <summary>The share of its speed a node keeps each thirtieth of a second.</summary>
	public float Air { get; set; }
	public float WindMultiplier { get; set; }
	public float WindAdded { get; set; }
	public float Gravity { get; set; }
	/// <summary>The share of the wearer's motion that moves the cloth along.</summary>
	public float Motion { get; set; }
	[Hide] public List<Node> Nodes { get; set; } = new();
	[Hide] public List<Link> Links { get; set; } = new();
	[Hide] public List<Capsule> Capsules { get; set; } = new();
	[Hide] public List<Follower> Followers { get; set; } = new();

	/// <summary>A piece of clothing's, on its wearer. Null if its file is for another skeleton.</summary>
	/// <param name="name">Its mesh.</param>
	/// <param name="file">How it swings.</param>
	/// <param name="clothing">Its own skeleton.</param>
	/// <param name="to">The model's bone for each of its own.</param>
	/// <param name="has">Which of its own the model has.</param>
	/// <param name="moved">How far each of its own moved to be on the wearer.</param>
	/// <param name="body">The wearer's skeleton: the model's first bones.</param>
	/// <param name="bodyBones">How many of the model's first bones cloth never moves.</param>
	/// <param name="names">The model's bones.</param>
	/// <param name="scale">How much bigger the model is than its meshes.</param>
	public static ClothData Make( string name, ClothFile file, Rig clothing, byte[] to, bool[] has, Vec3[] moved, Rig body, int bodyBones, List<string> names, float scale )
	{
		var own = clothing.Bones;
		if ( file.Nodes.Any( x => x.Bone >= own.Count || x.Bone < 0 && (x.Parent < 0 || file.Nodes[x.Parent].Bone < 0) ) || file.Capsules.Any( x => x.Bone >= body.Bones.Count ) )
			return null;

		bool OnBody( int bone ) => has[bone] && to[bone] < bodyBones;
		// The body's bone that one of the clothing's hangs from, or is
		int BodyBone( int bone )
		{
			while ( bone >= 0 && !OnBody( bone ) ) bone = own[bone].Parent;
			return bone < 0 ? 0 : to[bone];
		}

		Vector3 Point( Vec3 at ) => Units.Point( at * scale );

		// Only the bits of the capsules there are: the data has no room for all 32
		int Those( uint capsules ) => (int)(capsules & ((1u << file.Capsules.Count) - 1));

		var data = new ClothData
		{
			Name = name,
			Passes = file.Passes,
			Air = file.Air,
			WindMultiplier = file.WindMultiplier,
			WindAdded = file.WindAdded,
			Gravity = file.Gravity,
			Motion = file.Motion,
		};
		foreach ( var node in file.Nodes )
		{
			int bone = node.Bone >= 0 ? node.Bone : file.Nodes[node.Parent].Bone, from = BodyBone( bone );
			data.Nodes.Add( new Node
			{
				Bone = node.Bone >= 0 && has[bone] && !OnBody( bone ) ? names[to[bone]] : "",
				Body = names[from],
				Place = Point( own[bone].Position + moved[bone] + node.Offset - body.Bones[from].Position ),
				Parent = node.Parent,
				Link = node.ParentLink,
				Capsules = Those( node.Capsules ),
				Wind = node.Wind,
			} );
		}
		foreach ( var link in file.Links )
			data.Links.Add( new Link { A = link.A, B = link.B, Capsules = Those( link.Capsules ), Length = link.Length * scale * Units.Inches, Stretch = link.Stretch } );
		foreach ( var capsule in file.Capsules )
			data.Capsules.Add( new Capsule
			{
				Bone = capsule.Bone < 0 ? "" : names[capsule.Bone],
				Rounded = capsule.Rounded,
				Radius = capsule.Radius * scale * Units.Inches,
				From = Point( capsule.Position ),
				To = Point( capsule.Position + capsule.Axis * capsule.Height ),
			} );

		// The bones that hang from a node's without one of their own
		int NodeOf( int bone ) => file.Nodes.FindIndex( x => x.Bone == bone );
		for ( int b = 0; b < own.Count; b++ )
		{
			if ( !has[b] || OnBody( b ) || NodeOf( b ) >= 0 ) continue;
			int up = own[b].Parent;
			while ( up >= 0 && !OnBody( up ) && NodeOf( up ) < 0 ) up = own[up].Parent;
			if ( up >= 0 && !OnBody( up ) )
				data.Followers.Add( new Follower { Bone = names[to[b]], Node = NodeOf( up ), Place = Point( own[b].Position - own[up].Position ) } );
		}
		return data;
	}
}
