# Spike #302: does an untouched line sent as an ID-only stub stay unchanged?

Run 2026-12-09 on a throwaway test notebook (new section, new page), with `probe-302-stub-lines new`.

## Answer

- **(a) Text and formatting kept: no.** OneNote accepted the update (no error), but both stub lines came back **empty**: "Line A" (bold) and "Line C" lost their text and formatting. Their `lastModifiedTime` and even their `creationTime` moved to the write time: OneNote replaced them with new empty lines under the same objectIDs.
- **(b) "Last modified by" kept:** not tested on a two-account page. It's moot: the ticket says that if (a) fails, nothing changes.

**Decision per the ticket:** nothing changes. `update_page_elements` keeps sending untouched lines whole.

## XML sent (the Outline)

```xml
<?xml version="1.0" encoding="utf-8"?>
<Page ID="{9745ECBD-B917-47D1-84CA-936D530B122F}{1}{E19528685805755206021720176168716263656551751}" xmlns="http://schemas.microsoft.com/office/onenote/2013/onenote">
  <Outline objectID="{B6CCAE80-E9F2-4C0A-B5E1-5D93D3D43415}{50}{B0}">
    <Position x="36.0" y="86.4000015258789" z="0" />
    <Size width="72.0" height="40.28314971923828" />
    <OEChildren>
      <OE objectID="{B6CCAE80-E9F2-4C0A-B5E1-5D93D3D43415}{51}{B0}" />
      <OE creationTime="2026-12-09T16:15:59.000Z" lastModifiedTime="2026-12-09T16:15:59.000Z" objectID="{B6CCAE80-E9F2-4C0A-B5E1-5D93D3D43415}{57}{B0}" alignment="left" quickStyleIndex="0">
        <T><![CDATA[Line B edited]]></T>
      </OE>
      <OE objectID="{B6CCAE80-E9F2-4C0A-B5E1-5D93D3D43415}{62}{B0}" />
    </OEChildren>
  </Outline>
</Page>
```

## Outline before

```xml
<one:Outline lastModifiedTime="2026-12-09T16:15:59.000Z" objectID="{B6CCAE80-E9F2-4C0A-B5E1-5D93D3D43415}{50}{B0}">
    <one:Position x="36.0" y="86.4000015258789" z="0" />
    <one:Size width="72.0" height="40.28314971923828" />
    <one:OEChildren>
      <one:OE creationTime="2026-12-09T16:15:59.000Z" lastModifiedTime="2026-12-09T16:15:59.000Z" objectID="{B6CCAE80-E9F2-4C0A-B5E1-5D93D3D43415}{51}{B0}" alignment="left" quickStyleIndex="0" style="font-family:Aptos;font-size:11.0pt">
        <one:T><![CDATA[<span
style='font-weight:bold'>Line A</span>]]></one:T>
      </one:OE>
      <one:OE creationTime="2026-12-09T16:15:59.000Z" lastModifiedTime="2026-12-09T16:15:59.000Z" objectID="{B6CCAE80-E9F2-4C0A-B5E1-5D93D3D43415}{57}{B0}" alignment="left" quickStyleIndex="0">
        <one:T><![CDATA[Line B]]></one:T>
      </one:OE>
      <one:OE creationTime="2026-12-09T16:15:59.000Z" lastModifiedTime="2026-12-09T16:15:59.000Z" objectID="{B6CCAE80-E9F2-4C0A-B5E1-5D93D3D43415}{62}{B0}" alignment="left" quickStyleIndex="0">
        <one:Tag index="0" completed="false" disabled="false" creationDate="2026-12-09T16:15:59.000Z" />
        <one:T><![CDATA[Line C]]></one:T>
      </one:OE>
    </one:OEChildren>
  </one:Outline>
```

## Outline after

```xml
<one:Outline lastModifiedTime="2026-12-09T16:16:01.000Z" objectID="{B6CCAE80-E9F2-4C0A-B5E1-5D93D3D43415}{50}{B0}">
    <one:Position x="36.0" y="86.4000015258789" z="0" />
    <one:Size width="72.0" height="40.28314971923828" />
    <one:OEChildren>
      <one:OE creationTime="2026-12-09T16:16:01.000Z" lastModifiedTime="2026-12-09T16:16:01.000Z" objectID="{B6CCAE80-E9F2-4C0A-B5E1-5D93D3D43415}{51}{B0}" alignment="left" style="font-family:Aptos;font-size:11.0pt">
        <one:T><![CDATA[]]></one:T>
      </one:OE>
      <one:OE creationTime="2026-12-09T16:15:59.000Z" lastModifiedTime="2026-12-09T16:16:01.000Z" objectID="{B6CCAE80-E9F2-4C0A-B5E1-5D93D3D43415}{57}{B0}" alignment="left" quickStyleIndex="0">
        <one:T><![CDATA[Line B edited]]></one:T>
      </one:OE>
      <one:OE creationTime="2026-12-09T16:16:01.000Z" lastModifiedTime="2026-12-09T16:16:01.000Z" objectID="{B6CCAE80-E9F2-4C0A-B5E1-5D93D3D43415}{62}{B0}" alignment="left" style="font-family:Aptos;font-size:11.0pt">
        <one:T><![CDATA[]]></one:T>
      </one:OE>
    </one:OEChildren>
  </one:Outline>
```

Author attributes are left out above (test account only). The probe's per-line JSON report has them; all were unchanged on this single-account page.
