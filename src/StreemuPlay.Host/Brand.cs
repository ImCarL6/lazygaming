namespace StreemuPlay;

// Nome que a pessoa lê (janelas, bandeja, mensagens, atalhos): "Streemu Play", com espaço. O nome técnico é StreemuPlay
// (namespace, exe, pasta em LocalAppData, chave Run, nomes de arquivo). O nome anterior ao rebrand fica em LegacyNames;
// docs/MIGRACAO-STREEMUPLAY.md lista cada identificador e a exceção do app da TV (id Tizen), adiada para uma etapa futura.
public static class Brand
{
    public const string Name = "Streemu Play";
    public const string Short = "Play";
    public const string Former = LegacyNames.Product;
}
