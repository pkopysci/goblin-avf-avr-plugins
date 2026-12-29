using AVProEdgeMXNetLib.Components;
using goblin_tools.GenericEventArgs;
using goblin_tools.Logging;
using goblin_tools.Logging.LoggingTypes;

namespace AvProEdgeAvrs.AvpEndpoints;

// TODO: Add audio routing support.
internal class DecoderAvpEndpoint(string macAddress, ushort processorId, ushort index)
	: AvpEndpoint(macAddress, processorId, index)
{
	private readonly DecoderComponent _decoder = new();
	private readonly DestinationRouterComponent _router = new();
	private bool _decoderOnline;
	private bool _routerInitialized;

	public event EventHandler<GenericDualEventArgs<string, uint>>? VideoRouteChanged;

	public override bool IsOnline => _decoderOnline;

	public override bool IsInitialized => _routerInitialized;

	public uint CurrentVideoSource { get; private set; }

	public void RouteSource(uint input)
	{
		if (!IsOnline || !IsInitialized)
		{
			Logger.Error(
				LogServiceTypes.Hardware,
				LogDeviceTypes.Avr,
				nameof(DecoderAvpEndpoint),
				$"decoder {MacAddress} - RouteSource() - invalid state. online = {IsOnline}, init = {IsInitialized}");

			return;
		}

		_router.SetRoute((ushort)input);
		_router.TakeRoute();
	}

	public override void Initialize()
	{
		Logger.Debug(
			LogServiceTypes.Hardware,
			LogDeviceTypes.Avr,
			nameof(DecoderAvpEndpoint),
			$"decoder {MacAddress} - Initialize() - initializing with device {ProcessorId}");

		_decoder.OnOnline += Decoder_OnOnline;
		_decoder.OnInitialize += Decoder_OnInitialize;

		_router.OnInitialize += Router_OnInitialize;
		_router.OnSourceVideo += Router_OnSourceVideo;
		_router.SetEnableVideo(1);

		_decoder.Configure(ProcessorId, MacAddress, Index);
		_router.Configure(ProcessorId, Index, string.Empty);
	}

	private void Decoder_OnInitialize(object sender, AVProEdgeMXNetLib.EventArguments.DigEventArgs args)
	{
		NotifyInitializeChanged();
	}

	private void Decoder_OnOnline(object sender, AVProEdgeMXNetLib.EventArguments.DigEventArgs args)
	{
		_decoderOnline = args.Payload > 0;
		NotifyOnlineChanged();
	}

	private void Router_OnSourceVideo(object sender, AVProEdgeMXNetLib.EventArguments.AnaEventArgs args)
	{
		CurrentVideoSource = args.Payload;
		Notify(VideoRouteChanged, Index);
	}

	private void Router_OnInitialize(object sender, AVProEdgeMXNetLib.EventArguments.DigEventArgs args)
	{
		_routerInitialized = args.Payload > 0;
		NotifyInitializeChanged();
	}

	private void Notify(EventHandler<GenericDualEventArgs<string, uint>>? handler, uint arg)
	{
		handler?.Invoke(this, new GenericDualEventArgs<string, uint>(MacAddress, arg));
	}
}