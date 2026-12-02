# GymService API reference

Generated from the WSDL by `legacy-soap-mcp --gen-docs`. Endpoint: `http://localhost:5080/GymService.asmx`. Namespace: `http://gymsoft.example/`.

| Operation | MCP tool | Kind | Parameters |
|---|---|---|---|
| SearchMembers | `search_members` | read | `query`: string, `maxResults`: int (optional) |
| GetMember | `get_member` | read | `memberId`: int |
| GetMembershipStatus | `get_membership_status` | read | `memberId`: int |
| ListClasses | `list_classes` | read | `date`: date |
| BookClass | `book_class` | **write** (needs confirm) | `memberId`: int, `classId`: int |
| CancelBooking | `cancel_booking` | **write** (needs confirm) | `bookingId`: int |
| GetInvoices | `get_invoices` | read | `memberId`: int, `onlyUnpaid`: boolean (optional) |

## SearchMembers

Search members by name or email.

SOAPAction: `http://gymsoft.example/SearchMembers`

```xml
<soap:Envelope xmlns:soap="http://schemas.xmlsoap.org/soap/envelope/">
  <soap:Body>
    <SearchMembers xmlns="http://gymsoft.example/">
      <query>{query}</query>
      <maxResults>{maxResults}</maxResults>
    </SearchMembers>
  </soap:Body>
</soap:Envelope>
```

## GetMember

_No documentation in the WSDL._

SOAPAction: `http://gymsoft.example/GetMember`

```xml
<soap:Envelope xmlns:soap="http://schemas.xmlsoap.org/soap/envelope/">
  <soap:Body>
    <GetMember xmlns="http://gymsoft.example/">
      <memberId>{memberId}</memberId>
    </GetMember>
  </soap:Body>
</soap:Envelope>
```

## GetMembershipStatus

_No documentation in the WSDL._

SOAPAction: `http://gymsoft.example/GetMembershipStatus`

```xml
<soap:Envelope xmlns:soap="http://schemas.xmlsoap.org/soap/envelope/">
  <soap:Body>
    <GetMembershipStatus xmlns="http://gymsoft.example/">
      <memberId>{memberId}</memberId>
    </GetMembershipStatus>
  </soap:Body>
</soap:Envelope>
```

## ListClasses

_No documentation in the WSDL._

SOAPAction: `http://gymsoft.example/ListClasses`

```xml
<soap:Envelope xmlns:soap="http://schemas.xmlsoap.org/soap/envelope/">
  <soap:Body>
    <ListClasses xmlns="http://gymsoft.example/">
      <date>{date}</date>
    </ListClasses>
  </soap:Body>
</soap:Envelope>
```

## BookClass

_No documentation in the WSDL._

SOAPAction: `http://gymsoft.example/BookClass`

```xml
<soap:Envelope xmlns:soap="http://schemas.xmlsoap.org/soap/envelope/">
  <soap:Body>
    <BookClass xmlns="http://gymsoft.example/">
      <memberId>{memberId}</memberId>
      <classId>{classId}</classId>
    </BookClass>
  </soap:Body>
</soap:Envelope>
```

## CancelBooking

_No documentation in the WSDL._

SOAPAction: `http://gymsoft.example/CancelBooking`

```xml
<soap:Envelope xmlns:soap="http://schemas.xmlsoap.org/soap/envelope/">
  <soap:Body>
    <CancelBooking xmlns="http://gymsoft.example/">
      <bookingId>{bookingId}</bookingId>
    </CancelBooking>
  </soap:Body>
</soap:Envelope>
```

## GetInvoices

_No documentation in the WSDL._

SOAPAction: `http://gymsoft.example/GetInvoices`

```xml
<soap:Envelope xmlns:soap="http://schemas.xmlsoap.org/soap/envelope/">
  <soap:Body>
    <GetInvoices xmlns="http://gymsoft.example/">
      <memberId>{memberId}</memberId>
      <onlyUnpaid>{onlyUnpaid}</onlyUnpaid>
    </GetInvoices>
  </soap:Body>
</soap:Envelope>
```

