namespace LiberCode.Core.Preview;

/// <summary>In-memory address validation and explicit recovery; it never opens or fetches an address.</summary>
public sealed class PreviewAddressSession
{
    public sealed class RestoreRequest
    {
        internal RestoreRequest() { }
    }

    private string? _acceptedInput;
    private bool _allowRestore;
    private string? _acceptedReadAddress;
    public string Input { get; private set; } = "";
    public string DisplayedAddress { get; private set; } = "";
    public string? ValidatedReadAddress => !IsDirty && Error == PreviewAddressError.None ? _acceptedReadAddress : null;
    public bool IsDirty { get; private set; }
    public PreviewAddressError Error { get; private set; }
    public RestoreRequest? Recovery { get; private set; }

    public void BeginScope(string initial, bool allowRestore)
    {
        _allowRestore = allowRestore;
        var normalized = PreviewAddressPolicy.Normalize(initial);
        _acceptedReadAddress = normalized.Address;
        Input = _acceptedInput = normalized.Address ?? "";
        DisplayedAddress = Input;
        Error = PreviewAddressError.None;
        IsDirty = false;
        Recovery = null;
    }

    public void Edit(string value)
    {
        if (Input == value) return;
        Input = value;
        IsDirty = value.Length > 0 && !MatchesAccepted(value);
        Error = value.Length == 0 ? PreviewAddressError.Empty : PreviewAddressError.None;
        OfferRecovery();
    }

    public void Validate()
    {
        var normalized = PreviewAddressPolicy.Interpret(Input).Result;
        IsDirty = false;
        Error = normalized.Error;
        if (normalized.IsAccepted)
        {
            _acceptedReadAddress = PreviewAddressPolicy.Normalize(Input).Address;
            _acceptedInput = Input;
            DisplayedAddress = normalized.Address!;
        }
        OfferRecovery();
    }

    public bool TryRestore(RestoreRequest? request)
    {
        if (request is null || !ReferenceEquals(request, Recovery)) return false;
        Input = _acceptedReadAddress is null ? _acceptedInput! : DisplayedAddress;
        IsDirty = false;
        Error = PreviewAddressError.None;
        Recovery = null;
        return true;
    }

    private bool MatchesAccepted(string value) => value == _acceptedInput || value == DisplayedAddress;

    private void OfferRecovery() => Recovery = _allowRestore && DisplayedAddress.Length > 0 && !MatchesAccepted(Input)
        ? new RestoreRequest()
        : null;
}
