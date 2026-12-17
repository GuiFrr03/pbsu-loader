using PBSLoaderCommonMultiplayer.Protocol.Visual;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Visual
{
    public class SignOfferBookTests
    {
        [Fact]
        public void ChangingToAnotherSignOrphansThePackageOnlyWhenNobodyElseOffersIt()
        {
            var book = new SignOfferBook();
            book.Record(1, "aa", "Linha 1");
            book.Record(2, "aa", "Linha 1");
            book.Record(3, "bb", "Linha 2");

            Assert.Null(book.SignChanged(1, "linha 1"));
            Assert.Null(book.SignChanged(1, "Linha 9"));
            Assert.Equal("aa", book.SignChanged(2, ""));
            Assert.Null(book.SignChanged(2, "Linha 3"));
            Assert.Null(book.SignChanged(9, "Linha 3"));
            Assert.Equal("bb", book.Forget(3));
            Assert.Null(book.Forget(3));
        }

        [Fact]
        public void ClearForgetsEveryOffer()
        {
            var book = new SignOfferBook();
            book.Record(1, "aa", "Linha 1");

            book.Clear();

            Assert.Null(book.Forget(1));
        }
    }
}
