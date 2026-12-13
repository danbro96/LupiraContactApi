using System.ComponentModel;
using Lupira.Identity.Marten.AspNetCore;
using Lupira.Mcp;
using LupiraContactApi.Core.Application;
using LupiraContactApi.Core.Domain.Contacts;
using LupiraContactApi.Core.Domain.Identity;
using LupiraContactApi.Core.Domain.Shared;
using LupiraContactApi.Core.Dtos.AddressBooks;
using LupiraContactApi.Core.Dtos.Contacts;
using LupiraContactApi.Core.Dtos.Residencies;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace LupiraContactApi.Mcp;

/// <summary>
/// The agent's MCP tool surface, mounted at /mcp. Each tool resolves the caller via <see cref="CurrentUser{TPrincipal}"/>
/// and delegates to the same Core services as REST, so results are scoped to the member's accessible address books.
/// Non-Ok outcomes surface as a structured <see cref="McpException"/> tool error.
/// </summary>
[McpServerToolType]
public sealed class ContactTools
{
    [McpServerTool(Name = "search_contacts", UseStructuredContent = true)]
    [Description("Find contacts the caller can access, optionally by name.")]
    public static async Task<IReadOnlyList<ContactDto>> SearchContacts(
        ContactService contacts, CurrentUser<Principal> user,
        [Description("Free-text query over the contact's name.")] string? query = null)
    {
        var u = await user.GetAsync();
        return (await contacts.QueryAsync(u.Id, query, null)).Require();
    }

    [McpServerTool(Name = "list_thin_contacts", UseStructuredContent = true)]
    [Description("Check-in worklist: contacts ranked thinnest-first by completeness score (0..1 ascending). Kind-aware: organisation/venue cards are only scored on name/reach/address; the deceased on remembrance data. Each contact carries Completeness with ranked Gaps — the fields worth asking about. When a gap doesn't apply (grandma has no employer), acknowledge it via attach_metadata with {\"completeness\":{\"na\":[\"organisation\"]}} so it stops counting.")]
    public static async Task<IReadOnlyList<ContactDto>> ListThinContacts(
        ContactService contacts, CurrentUser<Principal> user,
        [Description("Restrict to one address book id.")] Guid? addressBookId = null,
        [Description("Only contacts scoring strictly below this (0..1). Default 1 = any contact with gaps.")] double? maxScore = null,
        [Description("Max contacts returned (default 25).")] int? take = null)
    {
        var u = await user.GetAsync();
        return (await contacts.ThinContactsAsync(u.Id, addressBookId, maxScore, take)).Require();
    }

    [McpServerTool(Name = "attach_metadata", UseStructuredContent = true)]
    [Description("Merge an arbitrary JSON object of metadata into a contact (top-level keys overwrite). Also the channel for completeness N/A acknowledgments: {\"completeness\":{\"na\":[\"organisation\",\"birthday\"]}} marks those rubric fields as not applicable so the contact's completeness score stops counting them.")]
    public static async Task<ContactDto> AttachMetadata(
        ContactService contacts, CurrentUser<Principal> user,
        [Description("The contact id.")] Guid contactId,
        [Description("A JSON object of metadata keys to merge.")] string metadataJson)
    {
        var u = await user.GetAsync();
        System.Text.Json.Nodes.JsonNode? node;
        try { node = System.Text.Json.Nodes.JsonNode.Parse(metadataJson); }
        catch (System.Text.Json.JsonException) { node = null; }
        if (node is not System.Text.Json.Nodes.JsonObject patch) throw new McpException("`metadataJson` must be a JSON object.");
        return (await contacts.AttachMetadataAsync(u.Id, contactId, patch)).Require();
    }

    [McpServerTool(Name = "create_contact", UseStructuredContent = true)]
    [Description("Create a contact in an address book (AddressBookId required). Kind = Individual (default) or Organization — use Organization for a business/venue card (a restaurant, clinic, airline); it skips person-only completeness asks. Name is structured parts; employer is set separately as an organization group. Notes/pronouns and a year-optional birthday can be set here.")]
    public static async Task<ContactDto> CreateContact(ContactService contacts, CurrentUser<Principal> user, CreateContactRequest request)
    {
        var u = await user.GetAsync();
        return (await contacts.CreateAsync(u.Id, request)).Require();
    }

    [McpServerTool(Name = "create_contacts_batch", UseStructuredContent = true)]
    [Description("Create many contacts in one call (each item carries its AddressBookId). Returns them in input order. Use for imports instead of repeated create_contact. Max 100; the whole batch fails on any forbidden book or channel conflict.")]
    public static async Task<IReadOnlyList<ContactDto>> CreateContactsBatch(ContactService contacts, CurrentUser<Principal> user, CreateContactsBatchRequest request)
    {
        var u = await user.GetAsync();
        return (await contacts.CreateBatchAsync(u.Id, request.Contacts)).Require();
    }

    [McpServerTool(Name = "resolve_contacts", UseStructuredContent = true)]
    [Description("Batch-match a list of names to existing contacts for import disambiguation. Per name: outcome Matched (one contact whose full name/nickname equals it, or the only contact holding every word of a multi-word name → contactId), Ambiguous (several, or a lone hit on a single word → see candidates), or NotFound; candidates are id+displayName. Case/diacritic-insensitive, not phonetic. Optionally scope to one AddressBookId.")]
    public static async Task<IReadOnlyList<ContactNameMatch>> ResolveContacts(ContactService contacts, CurrentUser<Principal> user, ResolveContactsByNameRequest request)
    {
        var u = await user.GetAsync();
        return (await contacts.ResolveByNameAsync(u.Id, request.Names, request.AddressBookId)).Require();
    }

    [McpServerTool(Name = "get_contact", UseStructuredContent = true)]
    [Description("Fetch one contact by id (search_contacts searches by name).")]
    public static async Task<ContactDto> GetContact(ContactService contacts, CurrentUser<Principal> user, [Description("The contact id.")] Guid contactId)
    {
        var u = await user.GetAsync();
        return (await contacts.GetAsync(u.Id, contactId)).Require();
    }

    [McpServerTool(Name = "update_contact", UseStructuredContent = true)]
    [Description("Merge-update a contact: provided scalars overwrite, provided channels/tags union onto the existing, null fields are kept (never wipes what it didn't mention). Use set_contact_channels/set_contact_tags to remove.")]
    public static async Task<ContactDto> UpdateContact(ContactService contacts, CurrentUser<Principal> user, [Description("The contact id.")] Guid contactId, ReviseContactRequest request)
    {
        var u = await user.GetAsync();
        return (await contacts.ReviseAsync(u.Id, contactId, request)).Require();
    }

    [McpServerTool(Name = "delete_contact", UseStructuredContent = true)]
    [Description("Soft-delete a contact (tombstoned; a subsequent create/import with the same uid resurrects it). Do not delete the dead — mark_contact_deceased keeps them in the graph. Refused for a member's own contact.")]
    public static async Task<string> DeleteContact(ContactService contacts, CurrentUser<Principal> user, [Description("The contact id.")] Guid contactId)
    {
        var u = await user.GetAsync();
        (await contacts.DeleteAsync(u.Id, contactId)).Require();
        return $"Deleted contact {contactId}.";
    }

    [McpServerTool(Name = "move_contacts", UseStructuredContent = true)]
    [Description("Move contacts to another address book, keeping their ids, so relations, group memberships and links elsewhere stay intact. Needs write access to the target and to each contact's current book. Returns each id's outcome: Moved, Unchanged (already there), NotFound or Forbidden. Max 500 per call.")]
    public static async Task<IReadOnlyList<ContactMoveResult>> MoveContacts(
        ContactService contacts, CurrentUser<Principal> user,
        [Description("The contacts to move.")] List<Guid> contactIds,
        [Description("The target address book id.")] Guid addressBookId)
    {
        var u = await user.GetAsync();
        return (await contacts.MoveManyAsync(u.Id, contactIds, addressBookId)).Require();
    }

    [McpServerTool(Name = "relate_contacts", UseStructuredContent = true)]
    [Description("Relate two contacts, from either side: kind is toContactId's role relative to contactId — 'toContactId is contactId's <kind>'. Example: 'X is Y's dad' → relate_contacts(contactId: Y, toContactId: X, kind: 'parent', label: 'dad'), or equally relate_contacts(contactId: X, toContactId: Y, kind: 'child'). Re-adding the same pair+kind updates it.")]
    public static async Task<ContactRelationEntryDto> RelateContacts(
        RelationshipService relationships, CurrentUser<Principal> user,
        [Description("Either contact of the relationship.")] Guid contactId,
        [Description("The other contact.")] Guid toContactId,
        [Description("parent|child|sibling|spouse|partner|friend|colleague|neighbor|other|grandparent|grandchild|auntuncle|niecenephew|cousin.")] string kind,
        [Description("Optional: contactId's own name for toContactId, e.g. 'dad'.")] string? label = null)
    {
        var u = await user.GetAsync();
        return (await relationships.UpsertAsync(u.Id, contactId, new AddContactRelationRequest { ToContactId = toContactId, Kind = ParseRelationKind(kind), Label = label })).Require();
    }

    [McpServerTool(Name = "end_contact_relation", UseStructuredContent = true)]
    [Description("End a relationship, from either side (ex-spouse, falling-out): it stays, flagged with an optional end date, and no longer asserts current kinship. Use unrelate_contacts only for relationships entered by mistake.")]
    public static async Task<ContactRelationEntryDto> EndContactRelation(
        RelationshipService relationships, CurrentUser<Principal> user,
        [Description("Either contact of the relationship.")] Guid contactId,
        [Description("The other contact; kind is its role relative to contactId.")] Guid toContactId,
        [Description("parent|child|sibling|spouse|partner|friend|colleague|neighbor|other|grandparent|grandchild|auntuncle|niecenephew|cousin.")] string kind,
        [Description("When the relationship ended (optional).")] DateOnly? until = null)
    {
        var u = await user.GetAsync();
        return (await relationships.EndAsync(u.Id, contactId, toContactId, ParseRelationKind(kind), until)).Require();
    }

    [McpServerTool(Name = "unrelate_contacts", UseStructuredContent = true)]
    [Description("Remove a relationship entered by mistake, from either side. A relationship that ran its course should be ended via end_contact_relation instead.")]
    public static async Task<string> UnrelateContacts(
        RelationshipService relationships, CurrentUser<Principal> user,
        [Description("Either contact of the relationship.")] Guid contactId,
        [Description("The other contact; kind is its role relative to contactId.")] Guid toContactId,
        [Description("parent|child|sibling|spouse|partner|friend|colleague|neighbor|other|grandparent|grandchild|auntuncle|niecenephew|cousin.")] string kind)
    {
        var u = await user.GetAsync();
        (await relationships.RemoveAsync(u.Id, contactId, toContactId, ParseRelationKind(kind))).Require();
        return $"Removed the {kind} relationship between {contactId} and {toContactId}.";
    }

    [McpServerTool(Name = "list_contact_relations", UseStructuredContent = true)]
    [Description("List a contact's relationships, identical whichever side stores them: each entry's kind is the other contact's role relative to this one (X is Y's parent ⇔ Y is X's child) and its label this contact's own name for them. Set includeInferred=true to also return kin derived from the parent/child graph (siblings, grandparents/-children, aunts/uncles, cousins, nieces/nephews), each tagged provenance=Inferred.")]
    public static async Task<IReadOnlyList<ContactRelationEntryDto>> ListContactRelations(
        RelationshipService relationships, CurrentUser<Principal> user,
        [Description("The contact whose relations to list.")] Guid contactId,
        [Description("Also return kin derived from the parent/child graph, tagged provenance=Inferred.")] bool includeInferred = false)
    {
        var u = await user.GetAsync();
        return (await relationships.ListAsync(u.Id, contactId, includeInferred)).Require();
    }

    [McpServerTool(Name = "list_contact_circles", UseStructuredContent = true)]
    [Description("Computed social circles (closeFamily, extendedFamily, friends, colleagues, household) around a focus contact — the caller's own linked contact unless focusId is given. Degree: 1 immediate, 2 two-generation kin, 3 cousin.")]
    public static async Task<ContactCirclesDto> ListContactCircles(
        ContactService contacts, CurrentUser<Principal> user,
        [Description("Focus contact; defaults to the caller's linked self-contact.")] Guid? focusId = null)
    {
        var u = await user.GetAsync();
        return (await contacts.CirclesAsync(u.Id, focusId)).Require();
    }

    [McpServerTool(Name = "mark_contact_deceased", UseStructuredContent = true)]
    [Description("Mark a contact as deceased (idempotent; date may be unknown). Deceased contacts stay in the kinship graph — never delete the dead.")]
    public static async Task<ContactDto> MarkContactDeceased(
        ContactService contacts, CurrentUser<Principal> user,
        [Description("The contact.")] Guid contactId,
        [Description("Date of death, if known.")] DateOnly? deathDate = null)
    {
        var u = await user.GetAsync();
        return (await contacts.SetDeceasedAsync(u.Id, contactId, deathDate)).Require();
    }

    [McpServerTool(Name = "clear_contact_deceased", UseStructuredContent = true)]
    [Description("Undo a deceased marking recorded in error.")]
    public static async Task<ContactDto> ClearContactDeceased(
        ContactService contacts, CurrentUser<Principal> user,
        [Description("The contact.")] Guid contactId)
    {
        var u = await user.GetAsync();
        return (await contacts.ClearDeceasedAsync(u.Id, contactId)).Require();
    }

    [McpServerTool(Name = "set_contact_profiles", UseStructuredContent = true)]
    [Description("Replace a contact's social/IM handles wholesale (telegram, messenger, whatsapp, signal, instagram…). Well-known services get the profile URL derived from the handle; set preferred=true on the handle that actually reaches the person. At most one preferred per service.")]
    public static async Task<ContactDto> SetContactProfiles(
        ContactService contacts, CurrentUser<Principal> user,
        [Description("The contact.")] Guid contactId,
        [Description("The full new list — an empty list clears.")] List<ContactSocialProfileInput> profiles)
    {
        var u = await user.GetAsync();
        return (await contacts.SetProfilesAsync(u.Id, contactId, profiles)).Require();
    }

    [McpServerTool(Name = "list_residencies", UseStructuredContent = true)]
    [Description("Where a contact lives, holidays and works: residencies at LupiraGeoApi places, current first. type = home|vacation|work|other; movedIn/movedOut are fuzzy dates ({year, month?, day?}); a past movedOut = former, future dates = planned.")]
    public static async Task<List<ResidencyDto>> ListResidencies(
        ResidencyService residencies, CurrentUser<Principal> user,
        [Description("The contact.")] Guid contactId)
    {
        var u = await user.GetAsync();
        return (await residencies.ListAsync(u.Id, contactId)).Require();
    }

    [McpServerTool(Name = "add_residency", UseStructuredContent = true)]
    [Description("Start a residency for a contact at a LupiraGeoApi place (resolve the address there first — no free text). Refused when it overlaps another residency of the contact at the same place.")]
    public static async Task<ResidencyDto> AddResidency(
        ResidencyService residencies, CurrentUser<Principal> user,
        [Description("The contact.")] Guid contactId,
        [Description("The LupiraGeoApi place id.")] Guid placeId,
        [Description("home|vacation|work|other.")] ContactAddressType type,
        [Description("Optional refinement, e.g. 'Summer house, Gotland'.")] string? label = null,
        [Description("When they moved in, as precise as known ({year, month?, day?}).")] FuzzyDate? movedIn = null,
        [Description("When they moved out, if they have.")] FuzzyDate? movedOut = null)
    {
        var u = await user.GetAsync();
        return (await residencies.AddAsync(u.Id, contactId, new ResidencyRequest { PlaceId = placeId, Type = type, Label = label, MovedIn = movedIn, MovedOut = movedOut })).Require();
    }

    [McpServerTool(Name = "revise_residency", UseStructuredContent = true)]
    [Description("Correct a residency wholesale: place, type, label, moved-in/out; omitted dates are cleared. To record a move, use move_out or move_contacts_home instead.")]
    public static async Task<ResidencyDto> ReviseResidency(
        ResidencyService residencies, CurrentUser<Principal> user,
        [Description("The residency id (from list_residencies).")] Guid residencyId,
        [Description("The LupiraGeoApi place id.")] Guid placeId,
        [Description("home|vacation|work|other.")] ContactAddressType type,
        [Description("Optional refinement, e.g. 'Summer house, Gotland'; omitted clears it.")] string? label = null,
        [Description("When they moved in, as precise as known ({year, month?, day?}).")] FuzzyDate? movedIn = null,
        [Description("When they moved out, if they have.")] FuzzyDate? movedOut = null)
    {
        var u = await user.GetAsync();
        return (await residencies.ReviseAsync(u.Id, residencyId, new ResidencyRequest { PlaceId = placeId, Type = type, Label = label, MovedIn = movedIn, MovedOut = movedOut })).Require();
    }

    [McpServerTool(Name = "move_out", UseStructuredContent = true)]
    [Description("End a residency: the contact moved out on the given date. To record a move to a new place, use move_contacts_home instead.")]
    public static async Task<ResidencyDto> MoveOut(
        ResidencyService residencies, CurrentUser<Principal> user,
        [Description("The residency id (from list_residencies).")] Guid residencyId,
        [Description("When they moved out ({year, month?, day?}).")] FuzzyDate movedOut)
    {
        var u = await user.GetAsync();
        return (await residencies.MoveOutAsync(u.Id, residencyId, movedOut)).Require();
    }

    [McpServerTool(Name = "move_contacts_home", UseStructuredContent = true)]
    [Description("Record that one or more contacts (a family, say) moved together: each one's current residencies at fromPlaceId end on movedIn, and a residency at toPlaceId starts then. All or nothing.")]
    public static async Task<List<ResidencyDto>> MoveContactsHome(
        ResidencyService residencies, CurrentUser<Principal> user,
        [Description("The contacts who move.")] List<Guid> contactIds,
        [Description("The LupiraGeoApi place they move to.")] Guid toPlaceId,
        [Description("When they moved in ({year, month?, day?}).")] FuzzyDate movedIn,
        [Description("The place they leave; omit when they leave nowhere.")] Guid? fromPlaceId = null,
        [Description("home|vacation|work|other (default home).")] ContactAddressType type = ContactAddressType.Home)
    {
        var u = await user.GetAsync();
        return (await residencies.MoveAsync(u.Id, new MoveRequest { ContactIds = contactIds, ToPlaceId = toPlaceId, Type = type, MovedIn = movedIn, FromPlaceId = fromPlaceId })).Require();
    }

    [McpServerTool(Name = "set_contact_channels", UseStructuredContent = true)]
    [Description("Replace a contact's reach channels (emails + phones) wholesale (empty clears). Each channel: medium=email|phone, value, optional type (home|work|cell|fax|…), preferred. At most one preferred per medium.")]
    public static async Task<ContactDto> SetContactChannels(
        ContactService contacts, CurrentUser<Principal> user,
        [Description("The contact.")] Guid contactId,
        [Description("The full new list — an empty list clears.")] List<ContactReachChannel> channels)
    {
        var u = await user.GetAsync();
        return (await contacts.SetChannelsAsync(u.Id, contactId, channels)).Require();
    }

    [McpServerTool(Name = "set_emergency_contacts", UseStructuredContent = true)]
    [Description("Replace a contact's emergency-contact designation wholesale (order = priority, empty clears). A designation, not a relation kind.")]
    public static async Task<ContactDto> SetEmergencyContacts(
        ContactService contacts, CurrentUser<Principal> user,
        [Description("The contact.")] Guid contactId,
        [Description("Emergency contact ids in priority order.")] List<Guid> contactIds)
    {
        var u = await user.GetAsync();
        return (await contacts.SetEmergencyContactsAsync(u.Id, contactId, contactIds)).Require();
    }

    [McpServerTool(Name = "set_contact_tags", UseStructuredContent = true)]
    [Description("Replace a contact's tags wholesale (empty clears). Tags are trimmed and de-duplicated case-insensitively; order is preserved.")]
    public static async Task<ContactDto> SetContactTags(
        ContactService contacts, CurrentUser<Principal> user,
        [Description("The contact.")] Guid contactId,
        [Description("The full new tag list — an empty list clears.")] string[] tags)
    {
        var u = await user.GetAsync();
        return (await contacts.SetTagsAsync(u.Id, contactId, tags)).Require();
    }

    [McpServerTool(Name = "set_contact_avatar", UseStructuredContent = true)]
    [Description("Set (or clear, with an empty value) a contact's avatar — a URL/media id, never image bytes.")]
    public static async Task<ContactDto> SetContactAvatar(
        ContactService contacts, CurrentUser<Principal> user,
        [Description("The contact.")] Guid contactId,
        [Description("Avatar URL/media id; empty clears.")] string? avatarRef = null)
    {
        var u = await user.GetAsync();
        return (await contacts.SetAvatarAsync(u.Id, contactId, avatarRef)).Require();
    }

    [McpServerTool(Name = "set_my_contact", UseStructuredContent = true)]
    [Description("Link the caller's identity to its own contact ('this card is me') — the default focus for list_contact_circles.")]
    public static async Task<string> SetMyContact(
        ContactService contacts, CurrentUser<Principal> user,
        [Description("The caller's own contact.")] Guid contactId)
    {
        var u = await user.GetAsync();
        (await contacts.LinkSelfContactAsync(u.Id, contactId)).Require();
        return $"Linked contact {contactId} as your self-contact.";
    }

    // Strict: a silently-defaulted kind would corrupt the edge.
    private static ContactRelationKind ParseRelationKind(string kind) =>
        Enum.TryParse<ContactRelationKind>(kind, true, out var k) ? k
            : throw new McpException($"Unknown kind '{kind}'. Use parent|child|sibling|spouse|partner|friend|colleague|neighbor|other|grandparent|grandchild|auntuncle|niecenephew|cousin.");

    [McpServerTool(Name = "list_address_books", UseStructuredContent = true)]
    [Description("List the address books the caller can access.")]
    public static async Task<IReadOnlyList<AddressBookDto>> ListAddressBooks(AddressBookService books, CurrentUser<Principal> user)
    {
        var u = await user.GetAsync();
        return (await books.ListAsync(u.Id)).Require();
    }

    [McpServerTool(Name = "create_address_book", UseStructuredContent = true)]
    [Description("Create an address book (Slug required); the caller becomes its owner.")]
    public static async Task<AddressBookDto> CreateAddressBook(
        AddressBookService books, CurrentUser<Principal> user,
        [Description("URL-safe short name, e.g. 'family'.")] string slug,
        [Description("Human-readable name.")] string? displayName = null)
    {
        var u = await user.GetAsync();
        return (await books.CreateAsync(u.Id, new CreateAddressBookRequest { Slug = slug, DisplayName = displayName })).Require();
    }

    [McpServerTool(Name = "bootstrap_me", UseStructuredContent = true)]
    [Description("Ensure the caller has a personal address book and a linked contact of its own — one carrying the login email in a readable book, else a new one in the personal book (idempotent); returns all accessible books.")]
    public static async Task<IReadOnlyList<AddressBookDto>> BootstrapMe(AddressBookService books, CurrentUser<Principal> user)
    {
        var u = await user.GetAsync();
        return (await books.BootstrapPersonalAsync(u.Id)).Require();
    }

    // ---- Contact groups (personal groupings + organizations) ----

    [McpServerTool(Name = "list_contact_groups", UseStructuredContent = true)]
    [Description("List the contact groups (personal groupings + organizations) in an address book.")]
    public static async Task<IReadOnlyList<ContactGroupDto>> ListContactGroups(
        ContactGroupService groups, CurrentUser<Principal> user, [Description("Address book id.")] Guid addressBookId)
    {
        var u = await user.GetAsync();
        return (await groups.ListAsync(u.Id, addressBookId)).Require();
    }

    [McpServerTool(Name = "create_contact_group", UseStructuredContent = true)]
    [Description("Create a contact group. kind = group|organization — an employer is an organization-kind group, and the Colleagues circle derives from shared organization membership.")]
    public static async Task<ContactGroupDto> CreateContactGroup(
        ContactGroupService groups, CurrentUser<Principal> user,
        [Description("Address book id.")] Guid addressBookId,
        [Description("Group name, e.g. 'Firefly'.")] string name,
        [Description("group|organization (default group).")] string kind = "group")
    {
        var u = await user.GetAsync();
        return (await groups.CreateAsync(u.Id, addressBookId, kind, name)).Require();
    }

    [McpServerTool(Name = "rename_contact_group", UseStructuredContent = true)]
    [Description("Rename a contact group.")]
    public static async Task<ContactGroupDto> RenameContactGroup(
        ContactGroupService groups, CurrentUser<Principal> user, [Description("Group id.")] Guid groupId, [Description("New name.")] string name)
    {
        var u = await user.GetAsync();
        return (await groups.RenameAsync(u.Id, groupId, name)).Require();
    }

    [McpServerTool(Name = "add_group_member", UseStructuredContent = true)]
    [Description("Add a contact to a group (re-adding updates the details). For an organization, role is the title held there and since/until bound the tenure — a person can hold several jobs via several memberships.")]
    public static async Task<ContactGroupDto> AddGroupMember(
        ContactGroupService groups, CurrentUser<Principal> user,
        [Description("Group id.")] Guid groupId,
        [Description("Contact to add.")] Guid contactId,
        [Description("Title/role held in an organization (optional).")] string? role = null,
        [Description("When the membership began (optional).")] DateOnly? since = null,
        [Description("When the membership ended (optional).")] DateOnly? until = null)
    {
        var u = await user.GetAsync();
        return (await groups.AddMemberAsync(u.Id, groupId, contactId, role, since, until)).Require();
    }

    [McpServerTool(Name = "remove_group_member", UseStructuredContent = true)]
    [Description("Remove a contact from a group.")]
    public static async Task<ContactGroupDto> RemoveGroupMember(
        ContactGroupService groups, CurrentUser<Principal> user, [Description("Group id.")] Guid groupId, [Description("Contact to remove.")] Guid contactId)
    {
        var u = await user.GetAsync();
        return (await groups.RemoveMemberAsync(u.Id, groupId, contactId)).Require();
    }

    [McpServerTool(Name = "move_contact_group", UseStructuredContent = true)]
    [Description("Move a contact group to another address book, keeping its id, name, kind, members and roles. Needs write access to both books. includeMembers=true also moves the member contacts living in the group's current book; members in other books stay put (Skipped). Lists each member's outcome when includeMembers is set.")]
    public static async Task<ContactGroupMoveResult> MoveContactGroup(
        ContactGroupService groups, CurrentUser<Principal> user,
        [Description("Group id.")] Guid groupId,
        [Description("The target address book id.")] Guid addressBookId,
        [Description("Also move the members that live in the group's current book.")] bool includeMembers = false)
    {
        var u = await user.GetAsync();
        return (await groups.MoveAsync(u.Id, groupId, addressBookId, includeMembers)).Require();
    }

    [McpServerTool(Name = "delete_contact_group", UseStructuredContent = true)]
    [Description("Delete a contact group.")]
    public static async Task<string> DeleteContactGroup(
        ContactGroupService groups, CurrentUser<Principal> user, [Description("Group id.")] Guid groupId)
    {
        var u = await user.GetAsync();
        (await groups.DeleteAsync(u.Id, groupId)).Require();
        return $"Deleted group {groupId}.";
    }

    [McpServerTool(Name = "grant_addressbook_owner", UseStructuredContent = true)]
    [Description("Grant a member access to an address book, by email. access = owner|read-write|read (default owner).")]
    public static async Task<OwnerGrantDto> GrantAddressbookOwner(
        AddressBookService books, CurrentUser<Principal> user,
        [Description("Address book id.")] Guid addressBookId,
        [Description("The member's login email.")] string email,
        [Description("owner|read-write|read.")] string access = "owner")
    {
        var u = await user.GetAsync();
        return (await books.GrantOwnerAsync(u.Id, addressBookId, new GrantOwnerRequest { Email = email, Access = access })).Require();
    }

    [McpServerTool(Name = "revoke_addressbook_owner", UseStructuredContent = true)]
    [Description("Revoke a member's access to an address book, by email. Fails if it would remove the last owner.")]
    public static async Task<string> RevokeAddressbookOwner(
        AddressBookService books, CurrentUser<Principal> user,
        [Description("Address book id.")] Guid addressBookId,
        [Description("The member's login email.")] string email)
    {
        var u = await user.GetAsync();
        (await books.RevokeOwnerAsync(u.Id, addressBookId, email)).Require();
        return $"Revoked {email}'s access to address book {addressBookId}.";
    }
}
